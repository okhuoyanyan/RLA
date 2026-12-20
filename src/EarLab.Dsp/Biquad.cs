using System.Numerics;

namespace EarLab.Dsp;

/// <summary>RBJ audio-EQ-cookbook biquad. Coefficients are normalised by a0.</summary>
public sealed class Biquad
{
    public double B0 { get; private set; } = 1;
    public double B1 { get; private set; }
    public double B2 { get; private set; }
    public double A0 { get; private set; } = 1;
    public double A1 { get; private set; }
    public double A2 { get; private set; }
    private double _s1, _s2;

    public Biquad() { }

    public static Biquad Create(EqBand band, double sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        double fs = sampleRate;
        double f0 = Math.Clamp(band.Frequency, 1.0, fs * 0.49);
        double q = Math.Max(0.05, band.Q);
        double gain = band.GainDb;
        double w0 = 2.0 * Math.PI * f0 / fs;
        double cos = Math.Cos(w0), sin = Math.Sin(w0);
        double alpha = sin / (2.0 * q);
        double b0, b1, b2, a0, a1, a2;
        switch (band.Type)
        {
            case EqBandType.Peak:
            {
                double A = Math.Pow(10.0, gain / 40.0);
                b0 = 1 + alpha * A; b1 = -2 * cos; b2 = 1 - alpha * A;
                a0 = 1 + alpha / A; a1 = -2 * cos; a2 = 1 - alpha / A;
                break;
            }
            case EqBandType.LowShelf:
            {
                double A = Math.Pow(10.0, gain / 40.0);
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(A) * alpha;
                b0 = A * ((A + 1) - (A - 1) * cos + twoSqrtAAlpha);
                b1 = 2 * A * ((A - 1) - (A + 1) * cos);
                b2 = A * ((A + 1) - (A - 1) * cos - twoSqrtAAlpha);
                a0 = (A + 1) + (A - 1) * cos + twoSqrtAAlpha;
                a1 = -2 * ((A - 1) + (A + 1) * cos);
                a2 = (A + 1) + (A - 1) * cos - twoSqrtAAlpha;
                break;
            }
            case EqBandType.HighShelf:
            {
                double A = Math.Pow(10.0, gain / 40.0);
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(A) * alpha;
                b0 = A * ((A + 1) + (A - 1) * cos + twoSqrtAAlpha);
                b1 = -2 * A * ((A - 1) + (A + 1) * cos);
                b2 = A * ((A + 1) + (A - 1) * cos - twoSqrtAAlpha);
                a0 = (A + 1) - (A - 1) * cos + twoSqrtAAlpha;
                a1 = 2 * ((A - 1) - (A + 1) * cos);
                a2 = (A + 1) - (A - 1) * cos - twoSqrtAAlpha;
                break;
            }
            case EqBandType.LowPass:
                b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = (1 - cos) / 2;
                a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case EqBandType.HighPass:
                b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = (1 + cos) / 2;
                a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case EqBandType.BandPass:
                b0 = alpha; b1 = 0; b2 = -alpha;
                a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case EqBandType.Notch:
                b0 = 1; b1 = -2 * cos; b2 = 1;
                a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            default: throw new ArgumentOutOfRangeException(nameof(band.Type));
        }
        return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A0 = 1.0, A1 = a1 / a0, A2 = a2 / a0 };
    }

    public Complex MagnitudeResponse(double frequency, double sampleRate)
    {
        double w = 2.0 * Math.PI * frequency / sampleRate;
        Complex z1 = Complex.FromPolarCoordinates(1.0, -w);
        Complex z2 = z1 * z1;
        Complex num = B0 + B1 * z1 + B2 * z2;
        Complex den = A0 + A1 * z1 + A2 * z2;
        if (den.Magnitude < 1e-30) return Complex.Zero;
        return num / den;
    }

    public double Magnitude(double frequency, double sampleRate) => MagnitudeResponse(frequency, sampleRate).Magnitude;

    public void Reset() { _s1 = 0; _s2 = 0; }

    public double Process(double x)
    {
        double y = B0 * x + _s1;
        _s1 = B1 * x - A1 * y + _s2;
        _s2 = B2 * x - A2 * y;
        return y;
    }

    public float ProcessFloat(float x)
    {
        double y = B0 * x + _s1;
        _s1 = B1 * x - A1 * y + _s2;
        _s2 = B2 * x - A2 * y;
        return (float)y;
    }
}
