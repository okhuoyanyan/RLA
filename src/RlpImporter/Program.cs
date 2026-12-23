using System;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("RLA · RLPlayer EQ 导入助手")]
[assembly: AssemblyProduct("RLA")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Rla.RlpImporter
{
    internal sealed class PortablePreset
    {
        internal string Name { get; private set; }
        internal string PeqJson { get; private set; }
        internal int EnabledCount { get; private set; }
        internal double PreampDb { get; private set; }

        internal static PortablePreset Load()
        {
            using (var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rla.EqPreset"))
            {
                PresetResource.Decode(data, out string name, out string peq);
                int count = LocalRlp.ValidatePeq(peq, out double preamp);
                return new PortablePreset { Name = name, PeqJson = peq, EnabledCount = count, PreampDb = preamp };
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                var preset = PortablePreset.Load();
                Application.Run(new ImportForm(preset));
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开这份 EQ 导入文件。\n\n" + ex.Message,
                    "RLA · RLPlayer EQ 导入助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
