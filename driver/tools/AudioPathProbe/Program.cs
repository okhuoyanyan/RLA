using System.Diagnostics;
using System.Globalization;
using NAudio.CoreAudioApi;
using NAudio.Wave;

static string Arg(string[] a, string name, string fallback = null)
{ int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback; }
static double Num(string[] a, string name, double fallback)
{ return double.TryParse(Arg(a, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback; }
static double Db(double v) => 20 * Math.Log10(Math.Max(1e-12, v));
static byte[] FloatBytes(float[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); return b; }

string target = Arg(args, "--name", "RLE AUDIO")!;
bool loopback = args.Contains("--loopback");
double seconds = Num(args, "--seconds", 12.0);
double amp = Num(args, "--amp", 0.2);
double freq = Num(args, "--freq", 1000.0);
int warmupMs = (int)Num(args, "--warmup", 300);
using var en = new MMDeviceEnumerator();
var allRender = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Cast<MMDevice>().ToList();
var allCapture = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Cast<MMDevice>().ToList();
var render = allRender.FirstOrDefault(d => d.FriendlyName.Contains(target, StringComparison.OrdinalIgnoreCase));
var capDev = allCapture.FirstOrDefault(d => d.FriendlyName.Contains(target, StringComparison.OrdinalIgnoreCase));
if (render == null || (!loopback && capDev == null)) { Console.WriteLine($"FAIL endpoint missing for '{target}'"); return 2; }
var rf = render.AudioClient.MixFormat;
Console.WriteLine($"TARGET {render.FriendlyName} | render {rf.SampleRate}Hz/{rf.Channels}ch/{rf.BitsPerSample}bit | mode={(loopback ? "WASAPI-LOOPBACK" : "CAPTURE-ENDPOINT")}");
int fs = rf.SampleRate, chOut = Math.Max(1, rf.Channels); int frames = (int)(fs * seconds);
var sig = new float[frames * chOut]; int fade = (int)(fs * 0.02);
for (int i = 0; i < frames; i++) { double env = Math.Min(1.0, Math.Min(i, frames - 1 - i) / (double)Math.Max(1, fade)); float v = (float)(Math.Sin(2 * Math.PI * freq * i / fs) * amp * env); for (int c = 0; c < chOut; c++) sig[i * chOut + c] = v; }

WasapiCapture cap = loopback ? new WasapiLoopbackCapture(render) : new WasapiCapture(capDev!, true, 50);
var gate = new object(); var byteChunks = new BufferedWaveProvider(cap.WaveFormat) { BufferDuration = TimeSpan.FromSeconds(seconds + 15), DiscardOnBufferOverflow = false, ReadFully = true };
int chunks = 0; long bytesSeen = 0;
cap.DataAvailable += (_, e) => { lock (gate) { chunks++; bytesSeen += e.BytesRecorded; byteChunks.AddSamples(e.Buffer, 0, e.BytesRecorded); } };
cap.StartRecording();
await Task.Delay(Math.Max(0, warmupMs));
var raw = new RawSourceWaveStream(new MemoryStream(FloatBytes(sig)), WaveFormat.CreateIeeeFloatWaveFormat(fs, chOut));
var done = new ManualResetEventSlim(false); var sw = Stopwatch.StartNew();
using (var output = new WasapiOut(render, AudioClientShareMode.Shared, true, 70))
{
    output.PlaybackStopped += (_, _) => done.Set();
    output.Init(raw); output.Play();
    if (!done.Wait((int)((seconds + 4) * 1000))) { Console.WriteLine("FAIL playback timeout"); output.Stop(); return 3; }
    sw.Stop();
}
await Task.Delay(400);
int bps = Math.Max(1, cap.WaveFormat.BitsPerSample / 8); int expected = 0; lock (gate) expected = byteChunks.BufferedBytes / bps;
var sp = byteChunks.ToSampleProvider(); var rec = new float[expected]; int got = 0; while (got < rec.Length) { int n = sp.Read(rec, got, rec.Length - got); if (n <= 0) break; got += n; }
try { cap.StopRecording(); } catch { } cap.Dispose();
int ch = Math.Max(1, cap.WaveFormat.Channels), inFs = cap.WaveFormat.SampleRate, rfms = got / ch;
Console.WriteLine($"play_elapsed_ms={sw.ElapsedMilliseconds} nominal_ms={(int)(seconds*1000)} capture_chunks={chunks} bytes={bytesSeen} decoded_frames={rfms} fmt={inFs}Hz/{ch}ch/{cap.WaveFormat.BitsPerSample}bit");
if (rfms < inFs) return 4;
for (int c = 0; c < Math.Min(2, ch); c++)
{
    var x = new double[rfms]; for (int i = 0; i < rfms; i++) x[i] = rec[i * ch + c];
    double peak = 0; int peakIdx = 0;
    for (int i = 0; i < rfms; i++) { double a = Math.Abs(x[i]); if (a > peak) { peak = a; peakIdx = i; } }
    // 1 ms RMS windows: 1 kHz = one whole cycle, so a healthy sine has a flat ~amp/sqrt(2) level.
    int w = Math.Max(16, inFs / 1000); int nw = rfms / w; var rms = new double[nw]; int firstWin = -1, lastWin = -1;
    for (int k = 0; k < nw; k++) { double e = 0; for (int j = 0; j < w; j++) { double v = x[k * w + j]; e += v * v; } rms[k] = Math.Sqrt(e / w); if (rms[k] > amp * 0.25) { if (firstWin < 0) firstWin = k; lastWin = k; } }
    if (firstWin < 0) { Console.WriteLine($"ch{c}: FAIL no signal; peak={peak:0.0000}"); continue; }
    // Find plateau level from median of interior 1 ms RMS.
    var interior = new List<double>(); for (int k = firstWin + 25; k <= lastWin - 25 && k < nw; k++) interior.Add(rms[k]); interior.Sort(); double med = interior.Count > 0 ? interior[interior.Count / 2] : 0;
    double threshold = med * 0.55; int gaps = 0, gapTotal = 0, maxGap = 0, cur = 0; var gapStarts = new List<double>();
    for (int k = firstWin + 25; k <= lastWin - 25; k++) { if (rms[k] < threshold) { gaps++; gapTotal++; cur++; if (cur == 1) gapStarts.Add((k - firstWin) / 1000.0); if (cur > maxGap) maxGap = cur; } else cur = 0; }
    // Adjacent sample discontinuity: max healthy delta for sine is peak * 2*pi*freq/inFs.
    double healthyMaxDelta = med * Math.Sqrt(2) * 2 * Math.PI * freq / inFs; double maxDelta = 0; int clicks = 0; int clickIdx = 0; int lastClick = -inFs; var clickTimes = new List<double>();
    for (int i = firstWin * w + 10; i <= Math.Min(rfms - 1, (lastWin + 1) * w - 10); i++) { double d = Math.Abs(x[i] - x[i - 1]); if (d > maxDelta) { maxDelta = d; clickIdx = i; } if (d > healthyMaxDelta * 1.35 + 0.001 && i - lastClick > inFs / 50) { clicks++; clickTimes.Add(((i - firstWin * w) / (double)inFs)); lastClick = i; } }
    double activeMs = (lastWin - firstWin + 1); // 1 ms windows
    Console.WriteLine($"ch{c}: peak={peak:0.0000}@{peakIdx/(double)inFs:0.000}s plateauRms={med:0.00000} ({Db(med):0.0} dBFS) activeSpan={activeMs:0}ms gapMs={gapTotal} maxGapMs={maxGap} gaps={gaps} maxDelta={maxDelta:0.00000} healthyMaxDelta={healthyMaxDelta:0.00000} discontinuities={clicks}");
    if (gapStarts.Count > 0) Console.WriteLine($"  gap starts(s): {string.Join(", ", gapStarts.Take(12).Select(v => v.ToString("0.000")))}");
    if (clickTimes.Count > 0) Console.WriteLine($"  discontinuity times(s): {string.Join(", ", clickTimes.Take(12).Select(v => v.ToString("0.000")))}");
}
return 0;