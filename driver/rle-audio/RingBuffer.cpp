#include "RingBuffer.h"

#define RING_BUFFER_TAG	'uBiR'

RingBuffer::RingBuffer()
	: m_BufferLock(NULL), m_Buffer(NULL), m_BufferLength(0),
	m_LinearBufferReadPosition(0), m_LinearBufferWritePosition(0), m_IsFilling(TRUE), m_AlignBuffer(NULL), m_nByteAlign(0), m_nByteAlignBufferCount(0)
{
}

RingBuffer::~RingBuffer()
{
	if (m_BufferLock != NULL)
	{
		KIRQL oldIrql;
		KeAcquireSpinLock(m_BufferLock, &oldIrql);
		if (m_Buffer != NULL)
		{
			ExFreePoolWithTag(m_Buffer, RING_BUFFER_TAG);
			m_Buffer = NULL;
		}
		if (m_AlignBuffer != NULL)
		{
			ExFreePoolWithTag(m_AlignBuffer, RING_BUFFER_TAG);
			m_AlignBuffer = NULL;
		}
		m_BufferLength = 0;
		m_LinearBufferReadPosition = 0;
		m_LinearBufferWritePosition = 0;
		KeReleaseSpinLock(m_BufferLock, oldIrql);

		ExFreePoolWithTag(m_BufferLock, RING_BUFFER_TAG);
		m_BufferLock = NULL;
	}
}

NTSTATUS RingBuffer::Init(SIZE_T bufferSize, SIZE_T nByteAlign)
{
	if (bufferSize == 0) return STATUS_INVALID_PARAMETER;
	if (nByteAlign == 0) nByteAlign = 4;

	if (m_BufferLock == NULL)
	{
		m_BufferLock = new(NonPagedPoolNx, sizeof(KSPIN_LOCK)) KSPIN_LOCK;
		if (m_BufferLock == NULL) return STATUS_INSUFFICIENT_RESOURCES;
		KeInitializeSpinLock(m_BufferLock);
	}

	BYTE* newBuffer = static_cast<BYTE*>(ExAllocatePoolWithTag(NonPagedPoolNx, bufferSize, RING_BUFFER_TAG));
	if (newBuffer == NULL) return STATUS_INSUFFICIENT_RESOURCES;

	BYTE* newAlign = static_cast<BYTE*>(ExAllocatePoolWithTag(NonPagedPoolNx, nByteAlign, RING_BUFFER_TAG));
	if (newAlign == NULL)
	{
		ExFreePoolWithTag(newBuffer, RING_BUFFER_TAG);
		return STATUS_INSUFFICIENT_RESOURCES;
	}

	KIRQL oldIrql;
	KeAcquireSpinLock(m_BufferLock, &oldIrql);
	if (m_Buffer != NULL) ExFreePoolWithTag(m_Buffer, RING_BUFFER_TAG);
	if (m_AlignBuffer != NULL) ExFreePoolWithTag(m_AlignBuffer, RING_BUFFER_TAG);
	m_Buffer = newBuffer;
	m_AlignBuffer = newAlign;
	m_BufferLength = bufferSize;
	m_nByteAlign = nByteAlign;
	m_nByteAlignBufferCount = 0;
	m_LinearBufferWritePosition = 0;
	m_LinearBufferReadPosition = 0;
	m_IsFilling = TRUE;
	KeReleaseSpinLock(m_BufferLock, oldIrql);

	return STATUS_SUCCESS;
}

NTSTATUS RingBuffer::Put(BYTE* pBytes, SIZE_T count)
{
	if (pBytes == NULL && count > 0) return STATUS_INVALID_PARAMETER;
	if (count == 0) return STATUS_SUCCESS;
	if (m_BufferLock == NULL) return STATUS_DEVICE_NOT_READY;

	KIRQL oldIrql;
	KeAcquireSpinLock(m_BufferLock, &oldIrql);

	if (m_Buffer == NULL || m_BufferLength == 0)
	{
		KeReleaseSpinLock(m_BufferLock, oldIrql);
		return STATUS_DEVICE_NOT_READY;
	}
	if (count > m_BufferLength)
	{
		KeReleaseSpinLock(m_BufferLock, oldIrql);
		return STATUS_BUFFER_TOO_SMALL;
	}

	NTSTATUS status = STATUS_SUCCESS;
	if ((m_LinearBufferWritePosition + count) - m_LinearBufferReadPosition > m_BufferLength)
	{
		status = STATUS_BUFFER_OVERFLOW;
		m_LinearBufferReadPosition = (m_LinearBufferWritePosition + count) - m_BufferLength;
	}

	SIZE_T bufferOffset = m_LinearBufferWritePosition % m_BufferLength;
	SIZE_T remaining = count;
	SIZE_T srcOffset = 0;
	while (remaining > 0)
	{
		SIZE_T runWrite = min(remaining, m_BufferLength - bufferOffset);
		RtlCopyMemory(m_Buffer + bufferOffset, pBytes + srcOffset, runWrite);
		bufferOffset = (bufferOffset + runWrite) % m_BufferLength;
		remaining -= runWrite;
		srcOffset += runWrite;
	}
	m_LinearBufferWritePosition += count;

	if (m_IsFilling && (m_LinearBufferWritePosition - m_LinearBufferReadPosition) >= (m_BufferLength / 4))
	{
		DPF(D_TERSE, ("RingBuffer filled with %u bytes.", (ULONG)(m_LinearBufferWritePosition - m_LinearBufferReadPosition)));
		m_IsFilling = FALSE;
	}

	KeReleaseSpinLock(m_BufferLock, oldIrql);
	return status;
}

NTSTATUS RingBuffer::Take(BYTE* pTarget, SIZE_T count, SIZE_T* readCount)
{
	if (readCount == NULL) return STATUS_INVALID_PARAMETER;
	*readCount = 0;
	if (pTarget == NULL && count > 0) return STATUS_INVALID_PARAMETER;
	if (m_BufferLock == NULL) return STATUS_DEVICE_NOT_READY;

	KIRQL oldIrql;
	KeAcquireSpinLock(m_BufferLock, &oldIrql);

	if (m_Buffer == NULL || m_BufferLength == 0 || m_IsFilling)
	{
		KeReleaseSpinLock(m_BufferLock, oldIrql);
		return STATUS_DEVICE_NOT_READY;
	}

	SIZE_T avail = (SIZE_T)(m_LinearBufferWritePosition - m_LinearBufferReadPosition);
	SIZE_T toRead = min(count, avail);
	SIZE_T bufferOffset = m_LinearBufferReadPosition % m_BufferLength;
	SIZE_T bytesRead = 0;
	while (toRead > 0)
	{
		SIZE_T runRead = min(toRead, m_BufferLength - bufferOffset);
		RtlCopyMemory(pTarget + bytesRead, m_Buffer + bufferOffset, runRead);
		bufferOffset = (bufferOffset + runRead) % m_BufferLength;
		toRead -= runRead;
		bytesRead += runRead;
	}
	*readCount = bytesRead;
	m_LinearBufferReadPosition += bytesRead;
	if (m_LinearBufferWritePosition == m_LinearBufferReadPosition)
	{
		m_IsFilling = TRUE;
	}

	KeReleaseSpinLock(m_BufferLock, oldIrql);
	return STATUS_SUCCESS;
}

SIZE_T RingBuffer::GetSize()
{
	return m_BufferLength;
}

SIZE_T RingBuffer::GetAvailableBytes()
{
	if (m_BufferLock == NULL) return 0;
	KIRQL oldIrql;
	KeAcquireSpinLock(m_BufferLock, &oldIrql);
	SIZE_T avail = m_IsFilling ? 0 : (SIZE_T)(m_LinearBufferWritePosition - m_LinearBufferReadPosition);
	KeReleaseSpinLock(m_BufferLock, oldIrql);
	return avail;
}

void RingBuffer::Clear()
{
	if (m_BufferLock == NULL) return;
	KIRQL oldIrql;
	KeAcquireSpinLock(m_BufferLock, &oldIrql);
	if (m_Buffer != NULL && m_BufferLength > 0) RtlZeroMemory(m_Buffer, m_BufferLength);
	m_IsFilling = TRUE;
	m_LinearBufferReadPosition = 0;
	m_LinearBufferWritePosition = 0;
	m_nByteAlignBufferCount = 0;
	KeReleaseSpinLock(m_BufferLock, oldIrql);
}
