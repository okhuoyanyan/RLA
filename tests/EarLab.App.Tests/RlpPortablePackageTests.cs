using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using EarLab.App.Services;
using EarLab.Dsp;
using Rla.RlpImporter;

namespace EarLab.App.Tests;

public sealed class RlpPortablePackageTests
{
    private static string Eq() => RlpBridgeService.BuildPeq(
        [new EqBand { Frequency=110, Type=EqBandType.LowShelf, GainDb=1.35, Q=.75 },
         new EqBand { Frequency=4100, Type=EqBandType.Peak, GainDb=-2.5, Q=1.1658 }], -2.375).PeqJson!;

    [Fact]
    public void PortableFileIsAStandaloneWindowsProgramWithJustOneDataResource()
    {
        const string name="星云 & 鼓 + 钢琴 · B";
        var dir=Directory.CreateTempSubdirectory("RLA-portable-");
        string path=Path.Combine(dir.FullName,"带空格的调音文件.exe");
        string json=Eq();
        RlpPortablePackage.Export(path,name,json);
        Assert.Single(dir.GetFiles());
        using var input=File.OpenRead(path);
        using var pe=new PEReader(input);
        Assert.Equal(Subsystem.WindowsGui,pe.PEHeaders.PEHeader!.Subsystem);
        var md=pe.GetMetadataReader();
        Assert.DoesNotContain(md.AssemblyReferences,h => !md.GetString(md.GetAssemblyReference(h).Name)
            .StartsWith("System",StringComparison.Ordinal) && md.GetString(md.GetAssemblyReference(h).Name)!="mscorlib");
        var resource=md.GetManifestResource(Assert.Single(md.ManifestResources));
        Assert.Equal("Rla.EqPreset",md.GetString(resource.Name));
        var section=pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
        var data=section.GetReader((int)resource.Offset,section.Length-(int)resource.Offset);
        var raw=data.ReadBytes(data.ReadInt32());
        PresetResource.Decode(new MemoryStream(raw),out string title,out string peq);
        Assert.Equal(name,title);
        Assert.Equal(json,peq);
        Assert.Equal(2,LocalRlp.ValidatePeq(peq,out double preamp));
        Assert.Equal(-2.375,preamp);
        raw[70]^=1;
        Assert.Throws<InvalidDataException>(()=>PresetResource.Decode(new MemoryStream(raw),out _,out _));
        Assert.Throws<InvalidDataException>(()=>PresetResource.Decode(new MemoryStream(raw[..180]),out _,out _));
    }

    [Fact]
    public void BadNamesAndFailedSavesNeverReplacePreviousExport()
    {
        var dir=Directory.CreateTempSubdirectory("RLA-portable-");
        string path=Path.Combine(dir.FullName,"original.exe");
        string json=Eq();
        RlpPortablePackage.Export(path,"方案 A",json);
        var original=File.ReadAllBytes(path);
        foreach(string name in new[]{"", " ", "A\nB",new string('音',47), new string('a',65)})
            Assert.Throws<InvalidDataException>(()=>RlpPortablePackage.Export(path,name,json));
        Assert.Throws<InvalidDataException>(()=>RlpPortablePackage.Export(path+".txt","A",json));
        Assert.Throws<InvalidDataException>(()=>RlpPortablePackage.Export(path,"A",new string('a',9000)));
        Assert.Equal(original,File.ReadAllBytes(path));
        Assert.Single(dir.GetFiles());
    }

    [Fact]
    public void DifferentNamesChangeOnlyTheReservedResource()
    {
        var json=Eq();
        var first=RlpPortablePackage.Create("A",json);
        var second=RlpPortablePackage.Create("B",json);
        int offset=first.AsSpan().IndexOf("RLA-EQ16-V1\n"u8);
        Assert.True(offset>0);
        Assert.Equal(first[..offset],second[..offset]);
        Assert.Equal(first[(offset+PresetResource.Size)..],second[(offset+PresetResource.Size)..]);
        Assert.False(first.AsSpan().SequenceEqual(second));
    }

    [Fact]
    public void RejectUnrelatedLaunchersAndCheckCancellation()
    {
        Assert.Empty(PlayerLocator.Candidates([Environment.ProcessPath!,@"\\server\music\RLPlayer.exe",
            "RLPlayer.exe","data:,RLPlayer.exe"],CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() =>
            PlayerLocator.Candidates(["RLPlayer.exe"],new CancellationToken(true)));
    }
}
