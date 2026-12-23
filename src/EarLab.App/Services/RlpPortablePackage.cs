using System.IO;
using Rla.RlpImporter;

namespace EarLab.App.Services;

// 模板作为 RLA 的内嵌资源随应用发布。导出只填充预留的数据区，接收端无需编译或解压。
internal static class RlpPortablePackage
{
    internal static void Export(string destination, string name, string peqJson)
    {
        var path = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(path),".exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将导入文件保存为 .exe 格式。");
        var bytes = Create(name,peqJson);
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".rla-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp,path,overwrite:true);
            created = false;
        }
        finally
        {
            if (created) try { File.Delete(temp); } catch (IOException) { }
        }
    }

    internal static byte[] Create(string name, string peqJson)
    {
        byte[] content = PresetResource.Encode(name,peqJson);
        using var source = typeof(RlpPortablePackage).Assembly.GetManifestResourceStream("Rla.RlpImporter.Template")
            ?? throw new InvalidDataException("当前 RLA 缺少 EQ 导入程序，请重新解压完整发行包。");
        var exe = new byte[checked((int)source.Length)];
        source.ReadExactly(exe);
        ReadOnlySpan<byte> marker = "RLA16-EMPTY-RESOURCE-1-2E8C43DA"u8;
        int pos = exe.AsSpan().IndexOf(marker);
        if (pos < 0 || pos + content.Length > exe.Length ||
            exe.AsSpan(pos+marker.Length).IndexOf(marker) >= 0 ||
            exe.AsSpan(pos+marker.Length, content.Length-marker.Length).ContainsAnyExcept((byte)'_'))
            throw new InvalidDataException("RLP 导入程序模板损坏，无法生成导入文件。");
        content.CopyTo(exe,pos);
        return exe;
    }
}
