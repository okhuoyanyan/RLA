using System.Net;
using System.Net.Http;
using System.Text.Json;
using Rla.RlpImporter;

namespace EarLab.App.Tests;

public sealed class LocalRlpTests
{
    private const string Name = "中文 &+测试=1";
    private static readonly string Peq = JsonSerializer.Serialize(new
    {
        bypass = 0, preamp = -3.5,
        bands = Enumerable.Range(1, 20).Select(i => new
        {
            i, on = i == 1, type = i == 1 ? "LS" : "PK", freq = 1000, gain = i == 1 ? 2.123 : 0, q = 1.4567
        })
    });

    // 完全在进程内响应，不打开端口，也不查询本机运行中的播放器。
    private sealed class Player : HttpMessageHandler
    {
        public string App = "RLPlayer";
        public string Version = "3.6.24";
        public string? Contents;
        public bool Duplicate;
        public bool Reject;
        public bool WrongValue;
        public int Writes;
        public int Reads;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("http://127.0.0.1:18899", request.RequestUri!.GetLeftPart(UriPartial.Authority));
            if (request.RequestUri.AbsolutePath == "/api/ping")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Reply(new { ok = true, app = App, version = Version });
            }
            Assert.Equal("/api/workbench/eqpresets", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                Writes++;
                var fields = System.Web.HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(5, fields.Count);
                Assert.Equal("store", fields["action"]);
                Assert.Equal("0", fields["apply"]);
                Assert.Equal("16", fields["id"]);
                Assert.Equal(Name, fields["name"]);
                Assert.Equal(Peq, fields["peq"]);
                if (Reject) return Reply(new { ok = false, error = "播放器拒绝写入" });
                Contents = Peq.Replace("\"bypass\":0", "\"bypass\":false");
                if (WrongValue) Contents = Contents.Replace("1.4567", "1.4568");
                return Reply(new { ok = true });
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Reads++;
            return Reply(new
            {
                ok = true, slots = Enumerable.Range(1, 16).Reverse().Select(i => new
                {
                    id = Duplicate ? "1" : i.ToString(), name = i == 16 && Contents != null ? Name : "",
                    empty = i != 16 || Contents == null,
                    peq = i == 16 && Contents != null ? JsonSerializer.Deserialize<object>(Contents) : null
                })
            });
        }

        private static HttpResponseMessage Reply(object body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
    }

    [Fact]
    public async Task StoresOnlyChosenSlotAndReadsItBack()
    {
        var player = new Player();
        using var client = new HttpClient(player);
        var list = await LocalRlp.ReadAsync(client, 18899, default);
        Assert.Equal("16", list.Slots.Last().Id);
        await LocalRlp.StoreAsync(list, list.Slots.Last(), Name, Peq, default);
        Assert.Equal(1, player.Writes);
        Assert.Equal(3, player.Reads);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("slot")]
    [InlineData("duplicate")]
    [InlineData("old")]
    [InlineData("name")]
    public async Task RejectsChangedOrUnsafeTargetBeforePosting(string scenario)
    {
        var player = new Player { Contents = Peq };
        using var client = new HttpClient(player);
        var list = await LocalRlp.ReadAsync(client, 18899, default);
        if (scenario == "version") player.Version = "3.7.0";
        if (scenario == "old") player.Version = "3.6.23";
        if (scenario == "slot") player.Contents = Peq.Replace("2.123", "2.124");
        if (scenario == "duplicate") player.Duplicate = true;
        string name = scenario == "name" ? new string('啊', 47) : Name;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalRlp.StoreAsync(list, list.Slots.Last(), name, Peq, default));
        Assert.Equal(0, player.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NeverRetriesRejectedOrUnverifiedPost(bool reject)
    {
        var player = new Player { Reject = reject, WrongValue = !reject };
        using var client = new HttpClient(player);
        var list = await LocalRlp.ReadAsync(client, 18899, default);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalRlp.StoreAsync(list, list.Slots.Last(), Name, Peq, default));
        Assert.Contains(reject ? "播放器拒绝写入" : "不一致", ex.Message);
        Assert.Equal(1, player.Writes);
    }

    [Fact]
    public async Task ChecksPlayerIdentityBeforeRequestingSlots()
    {
        var player = new Player { App = "Other" };
        using var client = new HttpClient(player);
        await Assert.ThrowsAsync<RlpNotRunningException>(() => LocalRlp.ReadAsync(client, 18899, default));
        Assert.Equal(0, player.Reads);
    }

    [Fact]
    public void ValidatesEmbeddedPeqBeforeConnecting()
    {
        Assert.Equal(1, LocalRlp.ValidatePeq(Peq, out var preamp));
        Assert.Equal(-3.5, preamp);
        foreach (var bad in new[] { Peq.Replace("true", "false"), Peq.Replace("1.4567", "21"),
            Peq.Replace("\"i\":2,", "\"i\":1,"), Peq.Replace("LS", "HP"),
            Peq.Replace("1000", "9"), Peq.Replace("-3.5", "-25"), Peq.Replace("2.123", "25"),
            Peq.Replace("\"bypass\":0", "\"bypass\":0,\"extra\":0"), Peq.Replace("1000", "01000"),
            Peq.Replace("\"bypass\":0", "\"__type\":\"x\",\"bypass\":0"), "{}" })
            Assert.Throws<InvalidOperationException>(() => LocalRlp.ValidatePeq(bad, out _));
    }
}
