#if WITH_CENTRAL
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// <c>--selftest-voz &lt;pasta&gt; [live]</c>: the Central's voice conversation. Without "live": the voice
/// reads a text aloud (Edge's voice through edge-tts), the page cleans what it reads, plays it and goes back to listening,
/// over a fake microphone. With "live": a fake microphone that says a sentence, so the whole round runs for real
/// (speech → text → Claude → answer read aloud).
/// </summary>
internal static class CentralVoiceChecks
{
    public static int Run(string folder, bool live)
    {
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        void Check(string name, bool ok, string? detail = null) => log.AppendLine((ok ? "ok   " : "FAIL ") + name + (ok || detail is null ? "" : "  → " + detail));

        // The voice itself, outside the page.
        using var speaker = new VoiceSpeaker();
        var (mp3, error) = speaker.SpeakAsync("Responda apenas com a palavra pronto.").GetAwaiter().GetResult();
        Check("voz do Edge gera o áudio", mp3 is { Length: > 2000 }, error);
        string? fakeAudio = null;
        if (live && mp3 is not null)
        {
            // The fake microphone: the sentence, then silence. In the temporary folder: the browser's argument takes no spaces.
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "qd-voz-teste")).FullName;
            var spoken = Path.Combine(dir, "fala.mp3");
            File.WriteAllBytes(spoken, Convert.FromBase64String(mp3));
            fakeAudio = Path.Combine(dir, "fala.wav");
            var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", $"-v error -y -i \"{spoken}\" -af \"adelay=1500,apad=pad_dur=6\" -ar 48000 -ac 1 \"{fakeAudio}\"") { CreateNoWindow = true, UseShellExecute = false });
            ffmpeg?.WaitForExit(30000);
            Check("microfone falso com a frase", File.Exists(fakeAudio) && new FileInfo(fakeAudio).Length > 50_000);
        }

        var args = "--disable-features=CalculateNativeWinOcclusion --use-fake-ui-for-media-stream --use-fake-device-for-media-stream --autoplay-policy=no-user-gesture-required"
            + (fakeAudio is null ? "" : $" --use-file-for-fake-audio-capture={fakeAudio}%noloop");
        var settings = new CentralSettings { Volatile = true, Maximized = false, LastTab = "claude" };
        using var form = new CentralForm(settings, Path.Combine(folder, "perfil"), args);
        form.Shown += async (_, _) =>
        {
            var screen = Screen.PrimaryScreen!;
            form.Bounds = new Rectangle(screen.Bounds.X, screen.Bounds.Bottom + 3000, 1280, 900);
            try { await RunAsync(form, folder, Check, live); }
            catch (Exception ex) { log.AppendLine("FAIL " + ex); }
            File.WriteAllText(Path.Combine(folder, "voz.txt"), log.ToString());
            form.Close();
        };
        Application.Run(form);
        return log.ToString().Contains("FAIL") ? 1 : 0;
    }

    private static async Task RunAsync(CentralForm form, string folder, Action<string, bool, string?> check, bool live)
    {
        void Check(string name, bool ok, string? detail = null) => check(name, ok, detail);
        var over = false;   // the chat over the sites is a page of its own
        async Task<string> Eval(string script) => over ? await CentralForm.EvalInAsync(form.SitePanels.FirstOrDefault()?.Tab, script) : await form.EvalAsync("claude", script);
        async Task<bool> Until(Func<Task<bool>> test, int seconds) { for (var i = 0; i < seconds * 4; i++) { if (await test()) return true; await Task.Delay(250); } return false; }
        async Task<JsonElement> State() { using var doc = JsonDocument.Parse(await Eval("JSON.stringify({ on: TALK.on, state: TALK.state, trail: TALK.trail, played: TALK.played, bar: !$('talkbar').hidden, q: TALK.q.length })")); return JsonDocument.Parse(doc.RootElement.GetString()!).RootElement.Clone(); }

        form.Select("claude");
        var ready = await Until(async () => form.FindPage("claude") is { PageReady: true } && (await Eval("typeof talkStart")) == "\"function\"", 30);
        Check("chat do Claude abriu com a conversa por voz", ready);
        if (!ready) return;
        Check("botão de conversa por voz ao lado do microfone", (await Eval("!!$('talk') && $('talk').nextElementSibling === $('mic')")) == "true");

        var cleaned = JsonSerializer.Deserialize<string>(await Eval("speakable('## Pronto\\n**Feito** em [painel](http://x.com) com `build.ps1`.\\n```\\nrm x\\n```\\n| a | b |\\n- item um 🚀 em E:\\\\pasta\\\\arquivo.txt')")) ?? "";
        Check("o que é lido sai sem markdown, código, tabela, link e emoji",
            cleaned.Contains("Pronto Feito em painel com build.ps1.") && cleaned.Contains("código na tela") && cleaned.Contains("item um") && !cleaned.Contains("rm x") && !cleaned.Contains("|") && !cleaned.Contains("http") && !cleaned.Contains("🚀") && cleaned.Contains("o arquivo"), cleaned);

        await Eval("talkStart()");
        var listening = await Until(async () => (await State()).GetProperty("state").GetString() == "listen", 10);
        var s = await State();
        Check("liga e fica ouvindo", listening && s.GetProperty("on").GetBoolean() && s.GetProperty("bar").GetBoolean(), s.ToString());

        if (!live)
        {
            await Eval("talkSpeak('Primeira frase do teste de voz. Segunda frase, que fecha a resposta.')");
            var spoke = await Until(async () => (await State()).GetProperty("state").GetString() == "speak", 20);
            await Task.Delay(500);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "voz-falando.png"), ImageFormat.Png);
            var done = await Until(async () => { var st = await State(); return st.GetProperty("played").GetProperty("edge").GetInt32() >= 1 && st.GetProperty("q").GetInt32() == 0 && st.GetProperty("state").GetString() == "listen"; }, 40);
            s = await State();
            Check("lê a resposta com a voz do Edge e volta a ouvir", spoke && done, s.ToString());

            // The pill: microphone off and on, reading aloud off (the answer only on screen) and on.
            Check("pílula: abrir · microfone · bola · voz · encerrar",
                (await Eval("['talkMic','talkOrb','talkVoice','talkEnd'].every(id => $(id) && $(id).offsetWidth > 0) && !$('talkCut')")) == "true");
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "voz-pilula-no-chat.png"), ImageFormat.Png);
            await Eval("talkMicToggle()");
            s = await State();
            Check("microfone desligado: para de ouvir", s.GetProperty("state").GetString() == "muted" && (await Eval("TALK.rec === null")) == "true", s.ToString());
            await Eval("talkMicToggle()");
            Check("microfone religado: volta a ouvir", await Until(async () => (await State()).GetProperty("state").GetString() == "listen", 5), (await State()).ToString());
            await Eval("talkVoiceToggle(); talkSpeak('Esta frase não deve ser lida.')");
            s = await State();
            Check("voz desligada: nada é lido, segue ouvindo", s.GetProperty("q").GetInt32() == 0 && s.GetProperty("state").GetString() == "listen", s.ToString());
            await Eval("talkVoiceToggle()");
        }
        else
        {
            // The fake microphone says the sentence: it goes to Claude by itself, and the answer is read aloud.
            var sent = await Until(async () => (await Eval("[...document.querySelectorAll('.user')].map(u => u.textContent).join('|')")).Contains("pronto", StringComparison.OrdinalIgnoreCase), 90);
            Check("ao vivo: a fala virou mensagem enviada sozinha", sent, (await State()).ToString());
            var answered = await Until(async () => { var st = await State(); return st.GetProperty("played").GetProperty("edge").GetInt32() >= 1; }, 150);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "voz-ao-vivo.png"), ImageFormat.Png);
            var back = await Until(async () => (await State()).GetProperty("state").GetString() == "listen", 30);
            Check("ao vivo: a resposta do Claude foi lida e voltou a ouvir", answered && back, (await State()).ToString());
        }

        await Eval("talkStop()");
        s = await State();
        Check("desliga: microfone solto e barra some", !s.GetProperty("on").GetBoolean() && !s.GetProperty("bar").GetBoolean() && (await Eval("TALK.stream === null")) == "true", s.ToString());
        if (!live)
        {
            // Over the browser the voice conversation is only the pill in the corner; "open" brings the chat back.
            form.OpenBrowserTab();
            form.OpenFloat();
            over = true;
            var floated = await Until(async () => form.FloatedChat is { Id: "claude", PageReady: true, View.Visible: true }
                && (await Eval("document.body.classList.contains('float')")) == "true", 25);
            Check("chat flutua sobre o navegador", floated);
            await Eval("talkStart()");
            var compact = await Until(async () => form.TalkCompact && (await Eval("document.body.classList.contains('compact')")) == "true", 10);
            var pill = form.FloatedChat?.View?.Bounds ?? Rectangle.Empty;
            var host = form.Current.View?.Bounds ?? Rectangle.Empty;
            var scale = form.DeviceDpi / 96f;   // the monitor the test window falls on decides (100% or 150%)
            Check("voz sobre o navegador: só a pílula no canto", compact && pill.Height < 90 * scale && pill.Width < 340 * scale && pill.Right > host.Right - 60 * scale && pill.Bottom > host.Bottom - 60 * scale, $"{pill} em {host}, escala {scale}");
            await Task.Delay(600);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "voz-pilula-navegador.png"), ImageFormat.Png);
            await Eval("$('talkOpen').click()");
            var opened = await Until(async () => !form.TalkCompact && (form.FloatedChat?.View?.Bounds.Height ?? 0) > 300, 5);
            Check("abrir a conversa mostra o chat inteiro, ainda em voz", opened && (await State()).GetProperty("on").GetBoolean());
            await Task.Delay(1200);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "voz-aberta-navegador.png"), ImageFormat.Png);
            await Eval("$('talkOpen').click()");
            Check("recolher volta à pílula", await Until(async () => form.TalkCompact, 5));
            await Eval("talkStop()");
            Check("encerrar devolve o chat ao tamanho normal", await Until(async () => !form.TalkCompact && (form.FloatedChat?.View?.Bounds.Height ?? 0) > 300, 5));

            // A picture of the Arsenal at the same size, for the visual review.
            form.Select("arsenal");
            await Task.Delay(6000);
            using (var picture = form.Capture()) picture.Save(Path.Combine(folder, "arsenal.png"), ImageFormat.Png);
        }
    }
}
#endif
