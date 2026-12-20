using System.Diagnostics;
using EarLab.App.Audio;
using EarLab.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

static string Arg(string[] a, string n, string fb) { int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : fb; }
string srcName = Arg(args, "--source", "RLE AUDIO Virtual Audio Cable");
string dstName = Arg(args, "--output", "USB Audio Device");
double seconds = double.TryParse(Arg(args, "--seconds", "15"), out double s) ? s : 15;
bool sharedOnly = args.Contains("--shared");
bool noEq = args.Contains("--no-eq");
bool allowVirtual = args.Contains("--allow-virtual-output");
bool observe = args.Contains("--observe-output");
bool directCapture = args.Contains("--direct-capture");
using var en = new MMDeviceEnumerator();
var render = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Cast<MMDevice>().ToList();
var captures = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Cast<MMDevice>().ToList();
var src = directCapture ? captures.FirstOrDefault(d => d.FriendlyName.Contains(srcName, StringComparison.OrdinalIgnoreCase)) : render.FirstOrDefault(d => d.FriendlyName.Contains(srcName, StringComparison.OrdinalIgnoreCase));
var dst = render.FirstOrDefault(d => d.FriendlyName.Contains(dstName, StringComparison.OrdinalIgnoreCase) && (allowVirtual || !d.FriendlyName.Contains("RLE AUDIO")));
if (src == null || dst == null) { Console.WriteLine($"FAIL source/dest not found src={srcName} dst={dstName}"); return 2; }
Console.WriteLine($"SRC {(directCapture ? "CAPTURE" : "RENDER")} {src.FriendlyName} ({src.AudioClient.MixFormat.SampleRate}Hz) -> DST {dst.FriendlyName} ({dst.AudioClient.MixFormat.SampleRate}Hz) preferExclusive={!sharedOnly} eq={(noEq ? "off" : "empty/linear")}");
using var bridge = new GlobalBridgeService { PreferExclusive = !sharedOnly, LatencyMs = 50 };
if (!noEq) bridge.UpdateEq(Array.Empty<EqBand>(), 0);
bridge.StateChanged += () => { var st = bridge.GetStatus(); Console.WriteLine($"STATE {st.State} err={st.Error}"); };
WasapiLoopbackCapture obs = null; BufferedWaveProvider obsBuf = null; var obsGate = new object();
if (observe) {
    obs = new WasapiLoopbackCapture(dst);
    obsBuf = new BufferedWaveProvider(obs.WaveFormat) { BufferDuration = TimeSpan.FromSeconds(seconds + 15), DiscardOnBufferOverflow = false, ReadFully = true };
    obs.DataAvailable += (_, e) => { lock (obsGate) obsBuf.AddSamples(e.Buffer, 0, e.BytesRecorded); };
    obs.StartRecording();
    Console.WriteLine($"OBSERVE {obs.WaveFormat.SampleRate}Hz/{obs.WaveFormat.Channels}ch/{obs.WaveFormat.BitsPerSample}bit {obs.WaveFormat.Encoding}");
}
await bridge.StartAsync(src.ID, dst.ID, default, directCapture);
var clock = Stopwatch.StartNew(); double minB = 1e9, maxB = 0; long samples = 0, zero = 0, low = 0, high = 0; double lastZeroSec = -1; var timeline = new List<string>();
while (clock.Elapsed.TotalSeconds < seconds) {
    var st = bridge.GetStatus(); double b = st.BufferMs; if (clock.Elapsed.TotalSeconds > 0.4) { minB = Math.Min(minB, b); maxB = Math.Max(maxB, b); samples++; if (b <= 0.1) zero++; if (b < 15) low++; if (b > 800) high++; if (b <= 0.1 && lastZeroSec < 0) lastZeroSec = st.CapturedSeconds; }
    if (timeline.Count < 1500 && samples % 8 == 0) timeline.Add($"{st.CapturedSeconds:0.00}:{b:0}");
    Thread.Sleep(10);
}
var fin = bridge.GetStatus(); double wall = clock.Elapsed.TotalSeconds; bridge.Stop();
if (observe) {
    await Task.Delay(400);
    int obBps = Math.Max(1, obs.WaveFormat.BitsPerSample / 8); int obExpect = 0; lock (obsGate) obExpect = obsBuf.BufferedBytes / obBps;
    var obSp = obsBuf.ToSampleProvider(); var obRec = new float[obExpect]; int obN = 0; while (obN < obRec.Length) { int got = obSp.Read(obRec, obN, obRec.Length - obN); if (got <= 0) break; obN += got; }
    try { obs.StopRecording(); } catch { } obs.Dispose();
    AnalyzeObserved(obRec, obN, obs.WaveFormat.Channels, obs.WaveFormat.SampleRate, 1000.0);
}
Console.WriteLine($"RESULT state={fin.State} wall={wall:0.00}s captured={fin.CapturedSeconds:0.0}s ratio={fin.CapturedSeconds/Math.Max(0.01,wall):0.000} format={fin.FormatText} mode={fin.OutputMode} bufferMin={minB:0.0}ms bufferMax={maxB:0.0}ms zeroSamples={zero}/{samples} low<15ms={low} high>800ms={high} firstZeroAtCaptured={lastZeroSec:0.0}s");
Console.WriteLine("TIMELINE capturedSec:bufferMs " + string.Join(" ", timeline.Take(180)));
return 0;

static void AnalyzeObserved(float[] rec, int got, int ch, int inFs, double freq)
{
    int rfms = got / ch;
    Console.WriteLine($"OBSERVED decoded_frames={rfms} duration={rfms/(double)inFs:0.000}s");
    for (int c = 0; c < Math.Min(2, ch); c++) {
        var x = new double[rfms]; for (int i = 0; i < rfms; i++) x[i] = rec[i * ch + c];
        int w = Math.Max(16, inFs / 1000); int nw = rfms / w; var rms = new double[nw]; int firstWin = -1, lastWin = -1; double peak = 0;
        for (int i = 0; i < rfms; i++) peak = Math.Max(peak, Math.Abs(x[i]));
        for (int k = 0; k < nw; k++) { double e = 0; for (int j = 0; j < w; j++) { double v = x[k * w + j]; e += v * v; } rms[k] = Math.Sqrt(e / w); if (rms[k] > 0.005) { if (firstWin < 0) firstWin = k; lastWin = k; } }
        if (firstWin < 0) { Console.WriteLine($"ch{c}: NO OBSERVED SIGNAL peak={peak:0.0000}"); continue; }
        var interior = new List<double>(); for (int k = firstWin + 25; k <= lastWin - 25 && k < nw; k++) interior.Add(rms[k]); interior.Sort(); double med = interior.Count > 0 ? interior[interior.Count / 2] : 0;
        int gaps = 0, gapTotal = 0, maxGap = 0, cur = 0; var gapStarts = new List<double>();
        for (int k = firstWin + 25; k <= lastWin - 25; k++) { if (rms[k] < med * 0.55) { gaps++; gapTotal++; cur++; if (cur == 1) gapStarts.Add((k - firstWin) / 1000.0); if (cur > maxGap) maxGap = cur; } else cur = 0; }
        double healthy = med * Math.Sqrt(2) * 2 * Math.PI * freq / inFs; double maxDelta = 0; int clicks = 0, lastClick = -inFs; var clickTimes = new List<double>();
        for (int i = firstWin * w + 10; i <= Math.Min(rfms - 1, (lastWin + 1) * w - 10); i++) { double d = Math.Abs(x[i] - x[i - 1]); if (d > maxDelta) maxDelta = d; if (d > healthy * 1.35 + 0.001 && i - lastClick > inFs / 50) { clicks++; clickTimes.Add((i - firstWin * w) / (double)inFs); lastClick = i; } }
        Console.WriteLine($"ch{c}: peak={peak:0.0000} plateauRms={med:0.00000} activeSpan={(lastWin - firstWin + 1)}ms gapMs={gapTotal} maxGapMs={maxGap} gaps={gaps} maxDelta={maxDelta:0.00000} healthyMaxDelta={healthy:0.00000} discontinuities={clicks}");
        if (gapStarts.Count > 0) Console.WriteLine("  gap starts(s): " + string.Join(", ", gapStarts.Take(16).Select(v => v.ToString("0.000"))));
        if (clickTimes.Count > 0) Console.WriteLine("  discontinuity times(s): " + string.Join(", ", clickTimes.Take(16).Select(v => v.ToString("0.000"))));
    }
}