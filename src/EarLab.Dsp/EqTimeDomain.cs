namespace EarLab.Dsp;

/// <summary>把 PEQ 频段实时作用到已知测量刺激（扫频或粉噪），用于自动调音的加 EQ 实测校验。</summary>
public static class EqTimeDomain
{
    public static double[] Apply(double[] stimulus, IReadOnlyList<EqBand> bands, double sampleRate)
    {
        var output = (double[])stimulus.Clone();
        var filters = bands.Where(b => b.Enabled).Select(b => Biquad.Create(b, sampleRate)).ToArray();
        if (filters.Length == 0) return output;
        for (int i = 0; i < output.Length; i++)
        {
            double x = output[i];
            foreach (var bq in filters) x = bq.Process(x);
            output[i] = x;
        }
        return output;
    }
}