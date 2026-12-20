using System.IO;
using System.Text;
using System.Windows;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Diagnostics;

public static class SmokeRunner
{
    public static async void Run(string logPath)
    {
        var lines = new List<string>();
        void Log(string s) => lines.Add(s);
        EarLabSession? session = null;
        try
        {
            session = new EarLabSession();
            Log($"devices render={session.RenderDevices.Count} capture={session.CaptureDevices.Count}");
            foreach (var d in session.RenderDevices) Log("  render: " + d.Name + " | " + d.SampleRate);
            foreach (var d in session.CaptureDevices) Log("  capture: " + d.Name + " | " + d.SampleRate);
            Log($"calibration={session.Calibration?.Name ?? "none"} points={session.Calibration?.Points.Count ?? 0} dir={(session.Calibration?.Invert == true ? "-" : "+")} warnings={string.Join(";", session.CalibrationWarnings)}");
            Log($"targets={session.Targets.Count}: {string.Join(", ", session.Targets.Select(t => t.Name))}");
            Log($"active output={session.OutputDeviceId} input={session.InputDeviceId} mode={session.CurrentMode().Label}");

            var v50out = session.RenderDevices.FirstOrDefault(d => d.Name.Contains("USB Audio Device", StringComparison.OrdinalIgnoreCase)) ?? session.RenderDevices.FirstOrDefault();
            var v50in = session.CaptureDevices.FirstOrDefault(d => d.Name.Contains("USB Audio Device", StringComparison.OrdinalIgnoreCase)) ?? session.CaptureDevices.FirstOrDefault();
            var dc = session.RenderDevices.FirstOrDefault(d => d.Name.Contains("DC-Elite", StringComparison.OrdinalIgnoreCase));
            Log($"selected v50out={(v50out?.Name ?? "none")} v50in={(v50in?.Name ?? "none")} otherDac={(dc?.Name ?? "none")}");
            Log($"mode v50={(v50out != null && v50in != null ? session.Audio.DescribeMode(v50out.Id, v50in.Id).Label : "n/a")} modeDac={(dc != null && v50in != null ? session.Audio.DescribeMode(dc.Id, v50in.Id).Label : "n/a")}");

            // playback test on 48k and 44.1k WAVs
            string wav48 = Path.Combine(Path.GetTempPath(), "earlab_smoke_48k.wav");
            string wav441 = Path.Combine(Path.GetTempPath(), "earlab_smoke_441k.wav");
            WriteTestWav(wav48, 48000, 3.0); WriteTestWav(wav441, 44100, 3.0);
            if (v50out != null)
            {
                using var player = new EqPlaybackService();
                player.SetOutputDevice(v50out.Id);
                player.UpdateEq(new[] { new EqBand { Type = EqBandType.Peak, Frequency = 1200, GainDb = 4, Q = 1.2 } }, -4.5);
                foreach (var wav in new[] { wav48, wav441 })
                {
                    player.OpenFiles(new[] { wav });
                    await Task.Delay(650);
                    var s1 = player.GetState(); Log($"play {Path.GetFileName(wav)} -> playing={s1.IsPlaying} pos={s1.Position.TotalSeconds:0.00}/{s1.Duration.TotalSeconds:0.00} fmt={s1.FormatText} out={s1.OutputText} err={s1.Error}");
                    player.PlayPause(); await Task.Delay(250);
                    var s2 = player.GetState(); Log($"  pause -> playing={s2.IsPlaying} pos={s2.Position.TotalSeconds:0.00} err={s2.Error}");
                    player.PlayPause(); await Task.Delay(450);
                    var s3 = player.GetState(); Log($"  resume -> playing={s3.IsPlaying} pos={s3.Position.TotalSeconds:0.00} err={s3.Error}");
                    player.Seek(TimeSpan.FromSeconds(1.5)); await Task.Delay(350);
                    var s4 = player.GetState(); Log($"  seek1.5 -> playing={s4.IsPlaying} pos={s4.Position.TotalSeconds:0.00} err={s4.Error}");
                    player.Stop(); await Task.Delay(150);
                    var s5 = player.GetState(); Log($"  stop -> playing={s5.IsPlaying} err={s5.Error}");
                }
            }

            if (v50out != null && v50in != null)
            {
                var lvl = await session.Audio.CheckLevelAsync(v50out.Id, v50in.Id, ChannelSide.Left, 0.16);
                Log($"level -> signal={lvl.HasSignal} peak={lvl.PeakDb:0.0} rms={lvl.RmsDb:0.0} noise={lvl.NoiseFloorDb:0.0} msg={lvl.Message}");
                var req = new MeasurementRequest { OutputDeviceId = v50out.Id, InputDeviceId = v50in.Id, Side = ChannelSide.Left, ModeOverride = "auto", Amplitude = 0.16, SweepSeconds = 2.8, NoiseSeconds = 5.0 };
                var m1 = await session.Audio.MeasureAsync(req, session.Calibration);
                Log($"M1 -> mode={m1.ModeCode} q={m1.Quality} peak={m1.PeakDb:0.0} signalRms={m1.SignalRmsDb:0.0} noise={m1.NoiseFloorDb:0.0} snr={m1.SnrDb:0.0} clip={m1.Clipping} warnings={string.Join(" || ", m1.Warnings)}");
                var raw = m1.RawCalibrated; Log("  M1 curve samples: " + string.Join(", ", new[] { 20.0, 100, 1000, 3000, 10000, 20000 }.Select(f => $"{f:0}Hz:{FrequencyCurve.InterpolateLog(raw, f):0.0}dB")));
                session.SetMeasurement(m1);
                var reqV50N = new MeasurementRequest { OutputDeviceId = v50out.Id, InputDeviceId = v50in.Id, Side = ChannelSide.Left, ModeOverride = "noise", Amplitude = 0.16, NoiseSeconds = 5.0 };
                var mv50 = await session.Audio.MeasureAsync(reqV50N, session.Calibration);
                Log($"M2(V50 same) -> mode={mv50.ModeCode} q={mv50.Quality} snr={mv50.SnrDb:0.0} warnings={string.Join(" || ", mv50.Warnings)}");
                Log("  M2(V50) curve: " + string.Join(", ", new[] { 20.0, 100, 1000, 3000, 10000, 20000 }.Select(f => $"{f:0}Hz:{FrequencyCurve.InterpolateLog(mv50.RawCalibrated, f):0.0}dB")));
                // use the measured curve + first target for auto-fit smoke
                var fit = EqOptimizer.Fit(session.GetAveragedCurve()!, session.Targets[0].Points, new EqFitOptions { MaxBands = 10, SampleRate = 48000 });
                Log($"uiauto-fit -> bands={fit.Bands.Count} rms={fit.BeforeWeightedRmsDb:0.00}->{fit.AfterWeightedRmsDb:0.00} preamp={fit.PreampDb:0.0}");
                session.SetEq(fit.Bands, fit.PreampDb, "smoke fit", false, true);
                session.SaveVersion("smoke baseline");
                Log("player eq after fit/save -> " + session.Player.GetState().ReferenceAvailable);
                string ap = Path.Combine(Path.GetTempPath(), "earlab_smoke_apo.txt");
                File.WriteAllText(ap, ApoExporter.BuildParametric(fit.Bands, fit.PreampDb, "smoke"));
                Log("APO export bytes=" + new FileInfo(ap).Length);
            }

            if (dc != null && v50in != null && v50out != null && dc.Id != v50out.Id)
            {
                Log("M2 check: output = " + dc.Name);
                var req2 = new MeasurementRequest { OutputDeviceId = dc.Id, InputDeviceId = v50in.Id, Side = ChannelSide.Left, ModeOverride = "auto", Amplitude = 0.16, NoiseSeconds = 5.0 };
                var m2 = await session.Audio.MeasureAsync(req2, session.Calibration);
                Log($"M2 -> mode={m2.ModeCode} q={m2.Quality} peak={m2.PeakDb:0.0} signalRms={m2.SignalRmsDb:0.0} noise={m2.NoiseFloorDb:0.0} snr={m2.SnrDb:0.0} clip={m2.Clipping} warnings={string.Join(" || ", m2.Warnings)}");
                var raw2 = m2.RawCalibrated; Log("  M2 curve samples: " + string.Join(", ", new[] { 20.0, 100, 1000, 3000, 10000, 20000 }.Select(f => $"{f:0}Hz:{FrequencyCurve.InterpolateLog(raw2, f):0.0}dB")));
            }
        }
        catch (Exception ex) { Log("SMOKE EXCEPTION: " + ex); }
        finally
        {
            try { session?.Dispose(); } catch { }
            try { File.WriteAllLines(logPath, lines, Encoding.UTF8); } catch { }
        }
        Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
    }

    private static void WriteTestWav(string path, int sampleRate, double seconds)
    {
        int n = (int)(sampleRate * seconds);
        int dataBytes = n * 2 * 2;
        using var fs = File.Create(path); using var bw = new BinaryWriter(fs);
        bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + dataBytes); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)2); bw.Write(sampleRate); bw.Write(sampleRate * 4); bw.Write((short)4); bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(dataBytes);
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)sampleRate;
            double fade = Math.Min(1.0, Math.Min(i / (sampleRate * 0.02), (n - i) / (sampleRate * 0.02)));
            short l = (short)(3200 * fade * (Math.Sin(2 * Math.PI * 440 * t) + 0.45 * Math.Sin(2 * Math.PI * 1800 * t)));
            short r = (short)(3200 * fade * (Math.Sin(2 * Math.PI * 660 * t) + 0.35 * Math.Sin(2 * Math.PI * 3200 * t)));
            bw.Write(l); bw.Write(r);
        }
    }
}
