using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// frames of the real panel for a narrated video, following a script (JSON) instead of a fixed loop:
/// for each stretch of time, what everyone does (work, coffee, stretch, sleep, look, cheer or the site choreography),
/// the hour, the weather, the cats and the quotas. Simulated readings only (no account, no PC data); deletes nothing.
///   QuotaDesk.exe --video-roteiro roteiro.json pasta   -> pasta\q-00000.jpg ... (one per frame, at "fps")
/// Script: { "fps": 30, "largura": 3840, "altura": 1404, "trechos": [ { "de": 0, "ate": 7, "acao": "auto" | "work" |
///   { "codex": "coffee", ... }, "hora": [13, 13], "clima": "PartlyCloudy", "gatos": "auto" | true | false,
///   "uso": { "codex": 30, "claude": 72, "antigravity": 20, "creative": 45 } } ] }
/// A new action reaches the rooms one after another ("escalonar" seconds apart, 0.12 by default), never all at once.
/// </summary>
internal static class VideoScript
{
    private static readonly string[] Order = ["codex", "claude", "antigravity", "creative", "org", "tech"];

    private sealed record Stretch(double From, double To, JsonElement Action, double HourFrom, double HourTo, Weather Weather,
        JsonElement Cats, Dictionary<string, double> Usage);

    public static int Render(string scriptPath, string folder)
    {
        Directory.CreateDirectory(folder);
        using var doc = JsonDocument.Parse(File.ReadAllText(scriptPath));
        var root = doc.RootElement;
        var fps = root.TryGetProperty("fps", out var f) ? f.GetDouble() : 30;
        var size = new Size(root.TryGetProperty("largura", out var w) ? w.GetInt32() : 3840, root.TryGetProperty("altura", out var h) ? h.GetInt32() : 1404);
        var stagger = root.TryGetProperty("escalonar", out var e) ? e.GetDouble() : 0.12;
        var only = root.TryGetProperty("so", out var so) ? (so[0].GetDouble(), so[1].GetDouble()) : (double.MinValue, double.MaxValue);
        var stretches = root.GetProperty("trechos").EnumerateArray().Select(s =>
        {
            var hour = s.TryGetProperty("hora", out var hh) ? hh : default;
            double H0 = hour.ValueKind == JsonValueKind.Array ? hour[0].GetDouble() : hour.ValueKind == JsonValueKind.Number ? hour.GetDouble() : 13;
            double H1 = hour.ValueKind == JsonValueKind.Array ? hour[1].GetDouble() : H0;
            var usage = new Dictionary<string, double> { ["codex"] = 30, ["claude"] = 48, ["antigravity"] = 22, ["creative"] = 45 };
            if (s.TryGetProperty("uso", out var u))
                foreach (var p in u.EnumerateObject()) usage[p.Name] = p.Value.GetDouble();
            return new Stretch(s.GetProperty("de").GetDouble(), s.GetProperty("ate").GetDouble(),
                s.TryGetProperty("acao", out var a) ? a.Clone() : default, H0, H1,
                s.TryGetProperty("clima", out var c) && Enum.TryParse<Weather>(c.GetString(), true, out var wx) ? wx : Weather.PartlyCloudy,
                s.TryGetProperty("gatos", out var g) ? g.Clone() : default, usage);
        }).ToList();

        var settings = new AppSettings { City = "São Paulo, SP", Latitude = -23.55, Longitude = -46.63 };
        var defaults = new AppSettings();
        var limits = new PcLimits(defaults.PcGpuTempLimit, defaults.PcCpuTempLimit, defaults.PcRamLimit, defaults.PcDiskFreeGb);
        var now = DateTimeOffset.Now;
        AgentStatus[] Agents(Dictionary<string, double> u)
        {
            ProviderSnapshot Q(string name, params LimitWindow[] ws) => new(name, ws, now);
            var spent = u["antigravity"] >= 100;
            return
            [
                new("codex", "Codex e Work", ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Codex", new LimitWindow("Semanal", u["codex"], now.AddDays(3.2), WindowKind.Weekly))),
                new("claude", "Claude Code", ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Claude", new LimitWindow("Semanal", u["claude"], now.AddDays(4.6), WindowKind.Weekly))),
                new("antigravity", "Antigravity", spent ? ActivityState.Idle : ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Antigravity", new LimitWindow("Semanal", u["antigravity"], now.AddDays(spent ? 0.09 : 5.1), WindowKind.Weekly) { Group = "Gemini" },
                        new LimitWindow("Semanal", 0, now.AddDays(5.1), WindowKind.Weekly) { Group = "Claude e GPT" }))
                    { AllWindows = [new LimitWindow("Semanal", u["antigravity"], now.AddDays(spent ? 0.09 : 5.1), WindowKind.Weekly) { Group = "Gemini" },
                        new LimitWindow("Semanal", 0, now.AddDays(5.1), WindowKind.Weekly) { Group = "Claude e GPT" }] },
                new("creative", "Criativos", ActivityState.Working, false, "Simulação", "Simulação",
                    Q("Magnific", new LimitWindow("Mensal", u["creative"], now.AddDays(12), WindowKind.Monthly))
                        with { Credits = new CreditFigures(3000 * (1 - u["creative"] / 100), 3000, 3000 * u["creative"] / 100, false) }),
            ];
        }
        DiskReading[] disks = [new("E", 1000, 428, 0, 0, 0), new("C", 475, 181, 90_000, 290_000, 3)];
        var render = new HeavyTask(TaskKind.Render, "Renderizando", "ffmpeg", null, DateTimeOffset.Now.AddMinutes(-3), "QuotaDesk-apresentacao", 0.62,
            TimeSpan.FromMinutes(2.5));
        PcSnapshot Pc(double cpu, double gpu, bool rendering = false) => new(DateTimeOffset.Now, cpu, 3200, rendering ? 74 : 58, true, "GPU Exemplo", gpu,
            rendering ? 66 : 51, 2100, 6144, 38, 0, rendering ? 21.8 : 14.5, 32, disks, false, null, [], [], [], rendering ? render : null, [],
            rendering ? PcVerdict.Rendering : PcVerdict.Free);
        var history = new List<PcSample>();
        var start = DateTimeOffset.Now.AddMinutes(-5);
        for (var s = 0; s < 100; s++)
        {
            var load = 12 + 30 * Math.Max(0, Math.Sin(s / 11.0));
            history.Add(new PcSample(start.AddSeconds(s * 3), load, load * 0.7, 45, 55, 50, 0));
        }
        var routine = new TodoView(
            [new("a", "Responder os clientes", true, null, false), new("b", "Gravar o vídeo do dia", false, "16:00", false), new("c", "Revisar a proposta", false, "18:30", false)],
            1, 3, "16:00", "Gravar o vídeo do dia", 2, 0);

        Stretch At(double t) => stretches.LastOrDefault(s => s.From <= t) ?? stretches[0];
        string ActionFor(string id, double t)
        {
            var s = At(t);
            var a = s.Action;
            if (a.ValueKind == JsonValueKind.Object) return a.TryGetProperty(id, out var x) ? x.GetString() ?? "auto" : "auto";
            return a.ValueKind == JsonValueKind.String ? a.GetString() ?? "auto" : "auto";
        }
        string Pose(string id, double t)
        {
            var i = Array.IndexOf(Order, id);
            var action = ActionFor(id, t - i * stagger);
            var ms = (long)(t * 1000) + i * 97;
            string Alt(int period, string a, string b) => ms / period % 2 == 0 ? a : b;
            string Coffee(string cup, string sip) => (ms + i * 500) % 2600 < 1500 ? cup : sip;
            const long loop = 16_000;
            return id switch
            {
                "codex" or "claude" or "antigravity" => action switch
                {
                    "work" => Alt(375, "type-a", "type-b"), "coffee" => Coffee("coffee", "sip"), "stretch" => "stretch",
                    "sleep" => "sleep", "look" => "look", "wait" => "wait", _ => SiteChoreography.Desk(id, ms, loop),
                },
                "creative" => action switch
                {
                    "work" => Alt(420, "draw-a", "draw-b"), "coffee" => Coffee("coffee", "sip"), "stretch" => "stretch",
                    "sleep" => "sleep", "look" => "look", "wait" => "rest", _ => SiteChoreography.Creative(ms, loop),
                },
                "org" => action switch
                {
                    "work" => Alt(300, "write", "write-b"), "coffee" => Coffee("sip", "rest"), "stretch" => "stretch",
                    "sleep" => "sleep", "look" => "look", "cheer" => Alt(400, "cheer", "cheer-b"), "wait" => "think",
                    _ => SiteChoreography.Org(ms, loop),
                },
                _ => action switch
                {
                    "work" => Alt(450, "work-a", "work-b"), "coffee" => Coffee("coffee", "sip"), "stretch" => "stretch",
                    "sleep" => "watch", "look" => "look", "cheer" => "thumbs", "wait" => "tablet", _ => SiteChoreography.Tech(ms, loop),
                },
            };
        }

        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        using var form = new MonitorForm();
        form.PcName = "PC";
        var end = stretches.Max(s => s.To);
        Stretch? shown = null;
        try
        {
            form.ShowTodo(true, routine);
            form.ShowPc(true, Pc(18, 12), history, limits);
            for (var n = (int)Math.Ceiling(Math.Max(0, only.Item1) * fps); n < end * fps && n < only.Item2 * fps; n++)
            {
                var t = n / fps;
                if (!stretches.Any(x => x.From <= t && t < x.To)) continue;   // gaps between the stretches are not drawn
                var s = At(t);
                var k = s.To > s.From ? Math.Clamp((t - s.From) / (s.To - s.From), 0, 1) : 0;
                var hour = s.HourFrom + (s.HourTo - s.HourFrom) * k;
                var ms = (long)(t * 1000);
                AnimClock.Fixed = 1_000 + ms;
                if (!ReferenceEquals(s, shown))
                {
                    form.ShowData(Agents(s.Usage));
                    var rendering = s.Usage.TryGetValue("render", out var r) && r > 0;
                    form.ShowPc(true, rendering ? Pc(78, 86, true) : Pc(18, 12), history, limits);
                    shown = s;
                }
                form.SkyProvider = _ => SkyService.Compute(DateTime.Today.AddHours(hour), settings, null, s.Weather);
                form.ResetSky();
                VoxelOffice.ForcedPoseFor = id => Pose(id, t);
                CreativeVoxelOffice.ForcedPose = Pose("creative", t);
                OrgVoxelOffice.ForcedPose = Pose("org", t);
                PcTech.ForcedPose = Pose("tech", t);
                RoomCats.ForceMoving = s.Cats.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => SiteChoreography.CatsUp(ms, 16_000),
                };
                using var bmp = form.Snapshot((int)(ms / 125), size);
                bmp.Save(Path.Combine(folder, $"q-{n:00000}.jpg"), jpeg, quality);
            }
            return 0;
        }
        finally
        {
            AnimClock.Fixed = null;
            VoxelOffice.ForcedPoseFor = null;
            CreativeVoxelOffice.ForcedPose = null;
            OrgVoxelOffice.ForcedPose = null;
            PcTech.ForcedPose = null;
            RoomCats.ForceMoving = false;
        }
    }
}
