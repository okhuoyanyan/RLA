using System.IO;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class FittedTargetNameTests
{
    private static EqBand Band(double gain) => new() { Frequency=180, GainDb=gain, Q=1.2 };

    [Fact]
    public void NameFollowsTheAudibleFitAcrossSelectionUndoAndReload()
    {
        var root=Directory.CreateTempSubdirectory("RLA-names-").FullName;
        using var session=new EarLabSession(root);
        session.ProjectName="行星";
        session.SetActiveTarget("harman-ie-2019");
        session.SetEq([Band(2)], -3, "拟合", fittedTargetName:session.ActiveTarget!.Name);
        session.SetActiveTarget("oratory1990-ie");
        Assert.Equal("行星 · Harman In-Ear 2019",RlpExport.HeadphoneName(session));
        session.SetEq([Band(1)], -4, "拟合", fittedTargetName:session.ActiveTarget!.Name);
        Assert.Equal("行星 · oratory1990 In-Ear",RlpExport.HeadphoneName(session));
        Assert.True(session.Undo());
        Assert.Equal("行星 · Harman In-Ear 2019",RlpExport.HeadphoneName(session));
        Assert.True(session.Redo());
        Assert.Equal("行星 · oratory1990 In-Ear",RlpExport.HeadphoneName(session));
        session.SetEq([Band(.5)], -4, "微调", manualEdit:true);
        Assert.True(session.LoadAbcdSlot(1));
        session.SetEq([Band(1)], -2, "手动");
        session.SetActiveTarget("harman-ie-2019");
        var file = Path.Combine(root,"test.rla.json");
        session.SaveProjectTo(file);
        using var second=new EarLabSession(Directory.CreateTempSubdirectory("RLA-reopen-").FullName);
        second.LoadProjectFrom(file);
        Assert.Equal("行星 · 手动调音",RlpExport.HeadphoneName(second));
        Assert.True(second.LoadAbcdSlot(0));
        Assert.Equal("行星 · oratory1990 In-Ear",RlpExport.HeadphoneName(second));
        second.SetActiveTarget(null);
        Assert.Empty(second.FittedTargetName);
    }

    [Fact]
    public void OlderProjectRecoversTheStoredFitAndDoesNotTrustSlotNicknames()
    {
        using var s=new EarLabSession(Directory.CreateTempSubdirectory("RLA-names-").FullName);
        s.RestoreProjectSnapshot(new ProjectFile { SchemaVersion=3, ProjectName="ND PLANET 行星",
            HeadphoneName="我的耳机", CurrentEqSource="实时听感 · 中性目标拟合",
            CurrentBands=[Band(1)], TargetId="harman-ie-2019", ActiveAbcdSlot=0,
            AbcdSlots=[new AbcdSlot{ Name="自己取的名字", IsSaved=true, TargetId="harman-ie-2019",
                Source="实时听感 · 中性目标拟合", Bands=[Band(1)] }] });
        Assert.Equal("ND PLANET 行星 · Harman In-Ear 2019.exe",RlpExport.FileName(RlpExport.HeadphoneName(s)));
        s.LoadAbcdSlot(1);
        s.LoadAbcdSlot(0);
        Assert.Equal("Harman In-Ear 2019",s.FittedTargetName);
    }
}
