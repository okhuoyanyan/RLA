using System.Collections.Generic;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Wave;

static List<MMDevice> Enumerate(MMDeviceEnumerator en, DataFlow flow) => en.EnumerateAudioEndPoints(flow, DeviceState.Active).ToList();
using var en = new MMDeviceEnumerator();
if (args.Contains("--list"))
{
    foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
    {
        Console.WriteLine(flow + ":");
        foreach (var d in Enumerate(en, flow)) Console.WriteLine($"  {d.FriendlyName} | {d.ID}");
    }
    return 0;
}
if (args.Contains("--default"))
{
    using var defDev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    try { Console.WriteLine($"DEFAULT RENDER: {defDev.FriendlyName} | vol={defDev.AudioEndpointVolume.MasterVolumeLevelScalar:0.000} mute={defDev.AudioEndpointVolume.Mute}"); } catch (Exception ex) { Console.WriteLine($"DEFAULT RENDER: {defDev.FriendlyName} | volume unavailable: {ex.Message}"); }
    return 0;
}
var targetName = args.Length >= 2 && args[0] == "--name" ? args[1] : "RLE AUDIO";
bool useLoopback = args.Contains("--loopback");
bool playOnly = args.Contains("--play-only");
bool MatchesTarget(MMDevice d) => d.FriendlyName.Contains(targetName, StringComparison.OrdinalIgnoreCase);
var render = Enumerate(en, DataFlow.Render).FirstOrDefault(MatchesTarget);
var captureDev = Enumerate(en, DataFlow.Capture).FirstOrDefault(MatchesTarget);
if (render == null || (!useLoopback && !playOnly && captureDev == null))
{
    Console.WriteLine($"FAIL: render/capture endpoint for '{targetName}' not found.");
    return 2;
}
var outFormat = render.AudioClient.MixFormat;
Console.WriteLine($"RENDER  {render.FriendlyName} | {render.State} | {outFormat.SampleRate}Hz/{outFormat.Channels}ch/{outFormat.BitsPerSample}bit");
if (!useLoopback && !playOnly) Console.WriteLine($"CAPTURE {captureDev!.FriendlyName} | {captureDev.State} | {captureDev.AudioClient.MixFormat.SampleRate}Hz/{captureDev.AudioClient.MixFormat.Channels}ch/{captureDev.AudioClient.MixFormat.BitsPerSample}bit");
double seconds = 2.0;
if (args.Contains("--seconds")) { int si = Array.IndexOf(args, "--seconds"); double sv; if (si + 1 < args.Length && double.TryParse(args[si + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sv) && sv >= 0.2 && sv <= 20) seconds = sv; }
double amplitude = args.Contains("--soft") ? 0.05 : 0.2;
int fs = outFormat.SampleRate;
int outCh = Math.Max(1, outFormat.Channels);
int frames = (int)(fs * seconds);
var signal = new float[frames * outCh];
int fade = (int)(fs * 0.02);
for (int i = 0; i < frames; i++)
{
    double env = Math.Min(1.0, Math.Min(i, frames - 1 - i) / (double)Math.Max(1, fade));
    float v = (float)(Math.Sin(2 * Math.PI * 1000.0 * i / fs) * amplitude * env);
    for (int c = 0; c < outCh; c++) signal[i * outCh + c] = v;
}

if (playOnly)
{
    var pRaw = new RawSourceWaveStream(new MemoryStream(ToFloatBytes(signal)), WaveFormat.CreateIeeeFloatWaveFormat(fs, outCh));
    var pDone = new ManualResetEventSlim(false);
    var pClock = System.Diagnostics.Stopwatch.StartNew();
    using (var pOut = new WasapiOut(render, AudioClientShareMode.Shared, true, 70))
    {
        pOut.PlaybackStopped += (_, _) => pDone.Set();
        pOut.Init(pRaw);
        pOut.Play();
        if (!pDone.Wait((int)((seconds + 3) * 1000))) { Console.WriteLine("FAIL: playback-only did not stop in time"); pOut.Stop(); return 3; }
    }
    Console.WriteLine($"PLAY_ONLY PASS: {render.FriendlyName} got {seconds}s 1kHz stereo amp={amplitude} in {pClock.ElapsedMilliseconds} ms");
    return 0;
}

var bytes = new List<byte>();
var gate = new object();
WasapiCapture capture = useLoopback ? new WasapiLoopbackCapture(render) : new WasapiCapture(captureDev!, true, 50);
var buffer = new BufferedWaveProvider(capture.WaveFormat) { DiscardOnBufferOverflow = false, ReadFully = true };
Console.WriteLine($"{(useLoopback ? "LOOPBACK" : "CAPTURE")} recording format: {capture.WaveFormat.SampleRate}Hz/{capture.WaveFormat.Channels}ch/{capture.WaveFormat.BitsPerSample}bit {capture.WaveFormat.Encoding}");
capture.DataAvailable += (_, e) => { lock (gate) buffer.AddSamples(e.Buffer, 0, e.BytesRecorded); };
capture.StartRecording();
int warmupMs = 300;
if (args.Contains("--warmup")) { int wi = Array.IndexOf(args, "--warmup"); if (wi + 1 < args.Length) int.TryParse(args[wi + 1], out warmupMs); }
await Task.Delay(Math.Max(0, warmupMs));
var raw = new RawSourceWaveStream(new MemoryStream(ToFloatBytes(signal)), WaveFormat.CreateIeeeFloatWaveFormat(fs, outCh));
var done = new ManualResetEventSlim(false);
var playClock = System.Diagnostics.Stopwatch.StartNew();
using (var output = new WasapiOut(render, AudioClientShareMode.Shared, true, 70))
{
    output.PlaybackStopped += (_, _) => done.Set();
    output.Init(raw);
    output.Play();
    if (!done.Wait((int)((seconds + 3) * 1000))) { Console.WriteLine("FAIL: playback did not stop in time"); output.Stop(); return 3; }
    playClock.Stop();
}
Console.WriteLine($"WasapiOut elapsed for nominal 2000 ms stream: {playClock.ElapsedMilliseconds} ms");
await Task.Delay(350);
int expect = 0;
lock (gate) { expect = buffer.BufferedBytes / Math.Max(1, capture.WaveFormat.BitsPerSample / 8); }
var recorded = new float[Math.Max(0, expect)];
var sp = buffer.ToSampleProvider();
int n = 0; while (n < recorded.Length) { int got = sp.Read(recorded, n, recorded.Length - n); if (got <= 0) break; n += got; }
try { capture.StopRecording(); } catch { }
capture.Dispose();
int inCh = Math.Max(1, capture.WaveFormat.Channels);
int inFs = capture.WaveFormat.SampleRate;
int recFrames = n / inCh;
Console.WriteLine($"captured={recFrames} frames, decode={n} samples, fmt={inFs}Hz/{inCh}ch/{capture.WaveFormat.BitsPerSample}bit {capture.WaveFormat.Encoding}; played={frames} frames ({seconds}s, 1kHz, amp {amplitude})");
bool pass = recFrames > inFs;
{
    int win = Math.Max(1, inFs / 10); var parts = new List<string>();
    for (int s = 0; s < recFrames && s / win < 40; s += win)
    {
        double e = 0; int eN = Math.Min(win, recFrames - s);
        for (int j = 0; j < eN; j++) { double x = recorded[(s + j) * inCh]; e += x * x; }
        parts.Add($"{Db(Math.Sqrt(e / Math.Max(1, eN))):0}");
    }
    Console.WriteLine("100ms RMS dBFS windows: " + string.Join(" ", parts));
}
for (int c = 0; c < Math.Min(inCh, 2); c++)
{
    double peak = 0, sum = 0; int first = -1, last = -1;
    for (int i = 0; i < recFrames; i++)
    {
        double v = recorded[i * inCh + c]; double a = Math.Abs(v); if (a > peak) peak = a;
        if (a > 0.01) { if (first < 0) first = i; last = i; }
        if (a > 0.005) sum += v * v;
    }
    int active = Math.Max(0, last - first + 1); double rms = active > 0 ? Math.Sqrt(sum / active) : 0;
    // Goertzel at 1 kHz on 4096 samples at active window center
    double mag1k = 0, mag500 = 0; int wlen = Math.Min(4096, Math.Max(0, last - first + 1));
    if (wlen > 0)
    {
        int start = first + Math.Max(0, (last - first + 1 - wlen) / 2);
        mag1k = Goertzel(recorded, inCh, c, start, wlen, 1000.0 / inFs);
        mag500 = Goertzel(recorded, inCh, c, start, wlen, 500.0 / inFs);
    }
    Console.WriteLine($"  ch{c}: peak={peak:0.0000} ({Db(peak):0.0} dBFS), activeRms={rms:0.0000} ({Db(rms):0.0} dBFS), active={active} frames ({1000.0*active/inFs:0} ms), first={first} ({1000.0*first/inFs:0.0} ms), Goertzel1k={mag1k:0.00}, Goertzel500={mag500:0.00}");
    bool thisPass = rms > 0.01 && mag1k > mag500 * 4 && active > inFs * 0.3;
    Console.WriteLine("  " + (thisPass ? "PASS channel" : "FAIL channel"));
    pass &= thisPass;
}
Console.WriteLine(pass ? $"PASS: {targetName} Render -> Capture stereo 1 kHz loopback confirmed" : "FAIL: no usable loopback signal");
return pass ? 0 : 4;

static double Db(double v) => 20 * Math.Log10(Math.Max(1e-12, v));
static byte[] ToFloatBytes(float[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); return b; }
static double Goertzel(float[] data, int channels, int ch, int start, int len, double freqNorm)
{
    double w = 2 * Math.PI * freqNorm, cw = Math.Cos(w), coeff = 2 * cw, s0, s1 = 0, s2 = 0;
    for (int i = 0; i < len; i++)
    {
        double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Math.Max(1, len - 1));
        s0 = data[(start + i) * channels + ch] * win + coeff * s1 - s2; s2 = s1; s1 = s0;
    }
    return Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - coeff * s1 * s2));
}