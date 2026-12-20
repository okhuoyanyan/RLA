namespace EarLab.Dsp;

public sealed record PlacementOptimizationResult(
    int BeforeScore,
    int AfterScore,
    double OptimalListenerFromFrontM,
    double OptimalListenerOffsetX,
    SpeakerToeInMode OptimalToeInMode,
    Dictionary<string, RoomVertex> OptimalSpeakerPositions,
    double[,] PressureHeatmap,
    string Headline,
    List<string> RenovationTips);

/// <summary>
/// 装修前 / 规划阶段一键摆位寻优器：
/// 基于三维房间驻波分布 (20–200 Hz 轴向+切向模态)、SBIR 边界反射谷、等边三角对称与倒相孔后墙间隙，
/// 自动搜索最优主箱、皇帝位与低音炮位置，并输出房间低频声压热力图。
/// </summary>
public static class RoomPlacementOptimizer
{
    /// <summary>计算综合低频驻波声压热力图（20–180 Hz）。当布局含低音炮或主箱时，结合声源实际坐标激发权重。</summary>
    public static double[,] ComputePressureHeatmap(RoomConfig room, int cols = 28, int rows = 36)
    {
        cols = Math.Clamp(cols, 12, 48);
        rows = Math.Clamp(rows, 12, 60);
        double w = Math.Max(2.0, room.RoomWidthM);
        double l = Math.Max(2.0, room.RoomLengthM);
        double h = Math.Max(2.0, room.RoomHeightM);
        double z = Math.Clamp(room.ListenerEarHeightM, 0.5, h - 0.3);

        // 收集低频有效声源（优先低音炮 LFE；无炮时使用主箱 FL/FR），让拖动声源时热力图真实联动变化！
        var sources = new List<(double X, double Y, double Z)>();
        if (room.SpeakerPositions.TryGetValue("LFE", out var subP))
            sources.Add((subP.X, subP.Y, Math.Clamp((room.SubwooferSizeInches * 3.0 + 10.0) / 200.0, 0.13, 0.34)));
        else
        {
            if (room.SpeakerPositions.TryGetValue("FL", out var flP)) sources.Add((flP.X, flP.Y, room.EffectiveWooferHeightM()));
            if (room.SpeakerPositions.TryGetValue("FR", out var frP)) sources.Add((frP.X, frP.Y, room.EffectiveWooferHeightM()));
        }

        // Dominant low-frequency modes (20..180 Hz)
        var modes = new List<(int Nx, int Ny, int Nz, double Weight)>();
        for (int nx = 0; nx <= 3; nx++)
            for (int ny = 0; ny <= 3; ny++)
                for (int nz = 0; nz <= 2; nz++)
                {
                    if (nx == 0 && ny == 0 && nz == 0) continue;
                    int order = (nx > 0 ? 1 : 0) + (ny > 0 ? 1 : 0) + (nz > 0 ? 1 : 0);
                    if (order > 2) continue;
                    double f = 0.5 * RoomAcoustics.SpeedOfSoundMps * Math.Sqrt(
                        Math.Pow(nx / w, 2) + Math.Pow(ny / l, 2) + Math.Pow(nz / h, 2));
                    if (f < 25 || f > 180) continue;
                    double srcGain = 1.0;
                    if (sources.Count > 0)
                    {
                        double sumG = 0;
                        foreach (var s in sources)
                            sumG += Math.Abs(Math.Cos(nx * Math.PI * s.X / w) * Math.Cos(ny * Math.PI * s.Y / l) * Math.Cos(nz * Math.PI * s.Z / h));
                        srcGain = 0.25 + 0.75 * (sumG / sources.Count);
                    }
                    modes.Add((nx, ny, nz, (order == 1 ? 1.0 : 0.45) * srcGain));
                }

        var grid = new double[rows, cols];
        double minV = double.MaxValue, maxV = double.MinValue;
        for (int r = 0; r < rows; r++)
        {
            double y = (r + 0.5) / rows * l;
            for (int c = 0; c < cols; c++)
            {
                double x = (c + 0.5) / cols * w;
                double energy = 0, wSum = 0;
                foreach (var (nx, ny, nz, wt) in modes)
                {
                    double p = Math.Cos(nx * Math.PI * x / w) * Math.Cos(ny * Math.PI * y / l) * Math.Cos(nz * Math.PI * z / h);
                    energy += wt * (p * p);
                    wSum += wt;
                }
                double val = wSum > 0 ? energy / wSum : 0.5;
                grid[r, c] = val;
                if (val < minV) minV = val;
                if (val > maxV) maxV = val;
            }
        }
        double span = Math.Max(1e-6, maxV - minV);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                grid[r, c] = (grid[r, c] - minV) / span; // 0 = null zone (cool), 1 = boom/pressure zone (hot)
        return grid;
    }

    public static PlacementOptimizationResult Optimize(RoomConfig room, SpeakerLayoutSpec layout)
    {
        var currentReport = RoomGeometryEngine.SimulatePlacement(room, layout);
        int beforeScore = currentReport.OverallScore;

        double w = Math.Max(2.0, room.RoomWidthM);
        double l = Math.Max(2.0, room.RoomLengthM);
        double minFront = room.PortLocation == BassPortLocation.Rear ? 0.65 : 0.35;
        minFront = Math.Min(minFront, l * 0.25);

        double bestScore = -1;
        double bestListenerY = room.ListenerFromFrontM;
        double bestSpkY = minFront;
        double bestHalfSpan = Math.Min(w * 0.30, 1.35);
        RoomVertex bestSub = new(Math.Clamp(w * 0.18, 0.35, w - 0.35), 0.45);
        var bestToe = room.FormFactor == SpeakerFormFactor.Desktop
            ? SpeakerToeInMode.EquilateralPointToListener
            : SpeakerToeInMode.GentleIn15;

        double[] listenerRatios = { 0.38, 0.56, 0.60, 0.62, 0.65 };
        double[] frontDists = room.FormFactor == SpeakerFormFactor.Desktop
            ? new[] { 0.35, 0.45, 0.60 }
            : new[] { minFront, Math.Min(l * 0.22, minFront + 0.25), Math.Min(l * 0.28, minFront + 0.55) };
        double[] halfSpanFracs = { 0.24, 0.28, 0.32, 0.36 };
        bool hasSub = layout.Channels.Any(c => c.Id == "LFE");
        var subCandidates = hasSub
            ? new List<RoomVertex>
            {
                new(Math.Clamp(w * 0.18, 0.32, w - 0.32), Math.Clamp(0.42, 0.30, l * 0.25)),
                new(Math.Clamp(w * 0.82, 0.32, w - 0.32), Math.Clamp(0.42, 0.30, l * 0.25)),
                new(Math.Clamp(w * 0.25, 0.32, w - 0.32), Math.Clamp(l * 0.16, 0.32, l * 0.30)),
                new(Math.Clamp(w * 0.75, 0.32, w - 0.32), Math.Clamp(l * 0.16, 0.32, l * 0.30)),
                new(Math.Clamp(w * 0.18, 0.32, w - 0.32), Math.Clamp(l * 0.50, 0.80, l - 0.50))
            }
            : new List<RoomVertex> { bestSub };

        // Evaluate candidate configurations using the full acoustic simulation report
        var trial = CloneBasic(room);
        foreach (double lr in listenerRatios)
        {
            double ly = Math.Clamp(l * lr, 1.0, l - 0.75);
            foreach (double fy in frontDists)
            {
                if (ly - fy < (room.FormFactor == SpeakerFormFactor.Desktop ? 0.75 : 1.5)) continue;
                foreach (double hf in halfSpanFracs)
                {
                    double halfSpan = Math.Clamp(w * hf, 0.45, w * 0.42);
                    double flX = w * 0.5 - halfSpan;
                    double frX = w * 0.5 + halfSpan;
                    var pFl = RoomGeometryEngine.ClampInside(new RoomVertex(flX, fy), room.Polygon, 0.22);
                    var pFr = RoomGeometryEngine.ClampInside(new RoomVertex(frX, fy), room.Polygon, 0.22);

                    foreach (var subP in subCandidates)
                    {
                        trial.ListenerFromFrontM = ly;
                        trial.ListenerOffsetX = 0;
                        trial.ToeInMode = bestToe;
                        trial.SpeakerPositions.Clear();
                        trial.SpeakerPositions["FL"] = pFl;
                        trial.SpeakerPositions["FR"] = pFr;
                        if (layout.Channels.Any(c => c.Id == "LFE"))
                            trial.SpeakerPositions["LFE"] = RoomGeometryEngine.ClampInside(subP, room.Polygon, 0.24);
                        if (layout.Channels.Any(c => c.Id == "FC"))
                            trial.SpeakerPositions["FC"] = RoomGeometryEngine.ClampInside(new RoomVertex(w * 0.5, fy), room.Polygon, 0.22);
                        PlaceSurrounds(trial, layout, new RoomVertex(w * 0.5, ly));
                        RoomGeometryEngine.EnsureInitialized(trial, layout);

                        var rep = RoomGeometryEngine.SimulatePlacement(trial, layout);
                        // 真正结合低音炮驻波耦合平滑度打分（不再同分伪寻优！）
                        double subFinePenalty = 0;
                        if (hasSub && trial.SpeakerPositions.TryGetValue("LFE", out var subEval))
                        {
                            double subZ = Math.Clamp((room.SubwooferSizeInches * 3.0 + 10.0) / 200.0, 0.13, 0.34);
                            subFinePenalty = RoomGeometryEngine.ComputeSubModalPenalty(subEval, subZ, new RoomVertex(w * 0.5, ly), room.ListenerEarHeightM, w, l, room.RoomHeightM) * 0.6;
                        }
                        // Prefer slight acoustic equilateral balance and comfortable listener depth from front wall (62% from front = 38% from rear)
                        double depthBonus = Math.Abs(ly - l * 0.62) < 0.25 ? 2.5 : 0;
                        double total = rep.OverallScore + depthBonus - subFinePenalty;
                        if (total > bestScore)
                        {
                            bestScore = total;
                            bestListenerY = ly;
                            bestSpkY = fy;
                            bestHalfSpan = halfSpan;
                            bestSub = hasSub ? trial.SpeakerPositions["LFE"] : subP;
                        }
                    }
                }
            }
        }

        // Build final optimal dictionary
        var finalRoom = CloneBasic(room);
        finalRoom.ListenerFromFrontM = Math.Round(bestListenerY, 2);
        finalRoom.ListenerOffsetX = 0;
        finalRoom.ToeInMode = bestToe;
        finalRoom.SpeakerPositions.Clear();
        finalRoom.SpeakerPositions["FL"] = RoomGeometryEngine.ClampInside(new RoomVertex(w * 0.5 - bestHalfSpan, bestSpkY), room.Polygon, 0.22);
        finalRoom.SpeakerPositions["FR"] = RoomGeometryEngine.ClampInside(new RoomVertex(w * 0.5 + bestHalfSpan, bestSpkY), room.Polygon, 0.22);
        if (layout.Channels.Any(c => c.Id == "LFE"))
            finalRoom.SpeakerPositions["LFE"] = RoomGeometryEngine.ClampInside(bestSub, room.Polygon, 0.24);
        if (layout.Channels.Any(c => c.Id == "FC"))
            finalRoom.SpeakerPositions["FC"] = RoomGeometryEngine.ClampInside(new RoomVertex(w * 0.5, bestSpkY), room.Polygon, 0.22);
        PlaceSurrounds(finalRoom, layout, new RoomVertex(w * 0.5, finalRoom.ListenerFromFrontM));
        RoomGeometryEngine.EnsureInitialized(finalRoom, layout);

        var afterRep = RoomGeometryEngine.SimulatePlacement(finalRoom, layout);
        var heatmap = ComputePressureHeatmap(finalRoom);

        var tips = new List<string>
        {
            $"主箱建议距前墙约 {bestSpkY * 100:0} cm（避开后墙反射深谷，且满足{(room.PortLocation == BassPortLocation.Rear ? "后置倒相孔呼吸间隙" : "常规箱体间隙")}）。",
            $"皇帝位建议距前墙 {finalRoom.ListenerFromFrontM:0.00} m（约占房间纵深 {finalRoom.ListenerFromFrontM / l * 100:0}%，避开 50% 驻波中心大坑）。",
            $"推荐朝向：{(bestToe == SpeakerToeInMode.GentleIn15 ? "轻微内拗 15°（兼顾宽广声场与人声聚焦）" : "三角直指皇帝位（桌面近场直达声更准）")}。"
        };
        if (hasSub)
        {
            var actualSub = finalRoom.SpeakerPositions["LFE"];
            tips.Add($"低音炮推荐位置：距左墙 {actualSub.X:0.00} m、距前墙 {actualSub.Y:0.00} m（已按 28–95 Hz 模态耦合平滑度筛选），记得预留 220V 电源与 RCA 暗线。");
        }
        tips.Add("装修吸音预留：图中「吸音」点留 5–10 cm 宽频吸音板，「扩散」点留后墙木质扩散体，四个墙角预留角落低频陷阱空间。");

        int delta = afterRep.OverallScore - beforeScore;
        string headline = delta > 0
            ? $"已优化摆位：声学评分从 {beforeScore} → {afterRep.OverallScore}（+{delta} 分）"
            : $"当前摆位已接近该房间最优（{afterRep.OverallScore} / 100）";

        return new PlacementOptimizationResult(
            beforeScore,
            afterRep.OverallScore,
            finalRoom.ListenerFromFrontM,
            0,
            bestToe,
            finalRoom.SpeakerPositions,
            heatmap,
            headline,
            tips);
    }

    private static void PlaceSurrounds(RoomConfig room, SpeakerLayoutSpec layout, RoomVertex listener)
    {
        foreach (var ch in layout.Channels)
        {
            if (room.SpeakerPositions.ContainsKey(ch.Id)) continue;
            double rad = ch.AzimuthDeg * Math.PI / 180.0;
            double dist = Math.Min(ch.DefaultDistanceM, Math.Min(room.RoomWidthM, room.RoomLengthM) * 0.48);
            var p = new RoomVertex(listener.X + dist * Math.Sin(rad), listener.Y - dist * Math.Cos(rad));
            room.SpeakerPositions[ch.Id] = RoomGeometryEngine.ClampInside(p, room.Polygon, 0.22);
        }
    }

    private static RoomConfig CloneBasic(RoomConfig src) => new()
    {
        LayoutId = src.LayoutId,
        WiringMode = src.WiringMode,
        SoundcardChannels = src.SoundcardChannels,
        RoomShapeId = src.RoomShapeId,
        RoomLengthM = src.RoomLengthM,
        RoomWidthM = src.RoomWidthM,
        RoomHeightM = src.RoomHeightM,
        ListenerFromFrontM = src.ListenerFromFrontM,
        ListenerOffsetX = src.ListenerOffsetX,
        ListenerEarHeightM = src.ListenerEarHeightM,
        CrossoverHz = src.CrossoverHz,
        InvertSubPolarity = src.InvertSubPolarity,
        ToeInMode = src.ToeInMode,
        ToeInDeg = src.ToeInDeg,
        FormFactor = src.FormFactor,
        SpeakerWidthCm = src.SpeakerWidthCm,
        SpeakerHeightCm = src.SpeakerHeightCm,
        SpeakerDepthCm = src.SpeakerDepthCm,
        StandOrDeskHeightCm = src.StandOrDeskHeightCm,
        PortLocation = src.PortLocation,
        PortDiameterCm = src.PortDiameterCm,
        TweeterHeightM = src.TweeterHeightM,
        Polygon = src.Polygon.Select(v => new RoomVertex(v.X, v.Y)).ToList(),
        Obstacles = src.Obstacles.Select(o => new RoomObstacle
        {
            Id = o.Id, Name = o.Name, Kind = o.Kind, CenterX = o.CenterX, CenterY = o.CenterY,
            WidthM = o.WidthM, DepthM = o.DepthM, HeightM = o.HeightM, BaseElevationM = o.BaseElevationM
        }).ToList()
    };
}
