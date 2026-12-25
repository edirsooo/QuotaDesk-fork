namespace AIUsageMonitor;

/// <summary>--selftest-todo: the routine's rules against a scratch file (never the user's own list).</summary>
internal static class TodoChecks
{
    public static string Run(string folder)
    {
        var log = new List<string>();
        var (passed, total) = (0, 0);
        void Check(string name, bool ok, string detail = "")
        {
            total++;
            if (ok) passed++;
            log.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " — " + detail : "")}");
        }

        var path = Path.Combine(folder, "selftest-todo.json");
        try
        {
            if (File.Exists(path)) File.Delete(path);
            var friday = new DateOnly(2026, 11, 13);
            using var store = new TodoStore(path, watch: false);
            var plain = store.Add("  Revisar   o roteiro ", friday);
            Check("texto é limpo de espaços sobrando", plain.Text == "Revisar o roteiro");
            var timed = store.Add("Renderizar", friday, new TimeOnly(14, 30));
            var daily = store.Add("Beber água", friday, new TimeOnly(9, 0), "daily");
            var weekdays = store.Add("Planejar o dia", friday, null, "weekdays");
            var weekly = store.Add("Relatório", friday, null, "weekly");
            var later = store.Add("Proposta", friday.AddDays(3));
            var goal = store.Add("Aprender um idioma", null, new TimeOnly(8, 0), "daily");
            Check("meta não guarda repetição", goal.Repeat == "none" && goal.Day is null);

            Check("hoje lista as cinco do dia", store.Today(friday).Count == 5, store.Today(friday).Count.ToString());
            Check("próximos traz a de segunda", store.Upcoming(friday).Single().Id == later.Id);
            Check("metas traz a sem data", store.Goals().Single().Id == goal.Id);
            // (One-off tasks left undone also show up on later days, as late; these two look at the repeating ones.)
            Check("sábado: das repetidas, só a diária", store.Today(friday.AddDays(1)).Where(i => i.Repeats).Select(i => i.Id).ToHashSet().SetEquals([daily.Id]),
                string.Join(",", store.Today(friday.AddDays(1)).Select(i => i.Text)));
            Check("sexta seguinte: diária, dias úteis e semanal", store.Today(friday.AddDays(7)).Where(i => i.Repeats).Select(i => i.Id).ToHashSet().SetEquals([daily.Id, weekdays.Id, weekly.Id]));
            Check("tarefa de sexta não feita aparece no sábado", store.Today(friday.AddDays(1)).Any(i => i.Id == plain.Id));

            store.Toggle(plain.Id, friday);
            store.Toggle(daily.Id, friday);
            Check("progresso conta as marcadas", store.Progress(friday) == (2, 5), store.Progress(friday).ToString());
            Check("tarefa feita hoje continua na lista de hoje", store.Today(friday).Any(i => i.Id == plain.Id));
            Check("tarefa repetida volta desmarcada no dia seguinte", !store.All.First(i => i.Id == daily.Id).IsDone(friday.AddDays(1)));
            Check("tarefa única feita não reaparece amanhã", store.Today(friday.AddDays(1)).All(i => i.Id != plain.Id));
            Check("tarefa única não feita fica atrasada amanhã", store.Today(friday.AddDays(1)).Any(i => i.Id == timed.Id && i.Late(friday.AddDays(1))));
            store.Toggle(plain.Id, friday);
            Check("desmarcar volta a contar", store.Progress(friday) == (1, 5));

            // Reminders: once, at their time, not for what is done, late ones stay quiet.
            Check("antes da hora nada toca", store.TakeDueReminders(friday.ToDateTime(new TimeOnly(8, 59))).Count == 0);
            Check("diária feita não toca às 9h", store.TakeDueReminders(friday.ToDateTime(new TimeOnly(9, 0))).Count == 0);
            var rung = store.TakeDueReminders(friday.ToDateTime(new TimeOnly(14, 30)));
            Check("14:30 toca a tarefa das 14:30", rung.Count == 1 && rung[0].Id == timed.Id);
            Check("não toca de novo no mesmo dia", store.TakeDueReminders(friday.ToDateTime(new TimeOnly(15, 0))).Count == 0);
            Check("próximo lembrete do dia", store.NextReminder(friday.ToDateTime(new TimeOnly(8, 0)))?.Item.Id == timed.Id);
            var nextDay = store.TakeDueReminders(friday.AddDays(1).ToDateTime(new TimeOnly(9, 1)));
            Check("diária toca de novo no dia seguinte", nextDay.Any(i => i.Id == daily.Id));
            Check("tarefa atrasada de ontem não toca hoje", store.TakeDueReminders(friday.AddDays(1).ToDateTime(new TimeOnly(15, 0))).All(i => i.Id != timed.Id));
            store.Update(timed.Id, "Renderizar", friday, new TimeOnly(16, 0), "none");
            Check("mudar a hora rearma o lembrete", store.TakeDueReminders(friday.ToDateTime(new TimeOnly(16, 0))).Any(i => i.Id == timed.Id));

            store.MoveTo(timed.Id, friday.AddDays(1));
            Check("adiar leva para amanhã", store.Today(friday).All(i => i.Id != timed.Id) && store.Upcoming(friday).Any(i => i.Id == timed.Id));
            var removed = store.All.First(i => i.Id == later.Id);
            store.Remove(later.Id);
            store.Restore(removed);
            Check("apagar e desfazer devolve a tarefa", store.All.Any(i => i.Id == later.Id));

            using (var reopened = new TodoStore(path, watch: false))
                Check("o arquivo guarda tudo", reopened.All.Count == store.All.Count && reopened.All.Any(i => i.Text == "Beber água"), reopened.All.Count.ToString());

            // Words to dates and times.
            Check("\"amanhã\" e \"amanha\"", TodoText.ParseDay("amanhã", friday) == friday.AddDays(1) && TodoText.ParseDay("Amanha", friday) == friday.AddDays(1));
            Check("\"sexta\" numa sexta é a próxima", TodoText.ParseDay("sexta", friday) == friday.AddDays(7));
            Check("\"seg\" é segunda", TodoText.ParseDay("seg", friday) == friday.AddDays(3));
            Check("\"25/11\" neste ano", TodoText.ParseDay("25/11", friday) == new DateOnly(2026, 11, 25));
            Check("\"05/01\" já passou: ano que vem", TodoText.ParseDay("05/01", friday) == new DateOnly(2027, 1, 5));
            Check("data impossível é recusada", TodoText.ParseDay("32/13", friday) is null && TodoText.ParseDay("xyz", friday) is null);
            Check("horas: 8, 08:30, 8h, 9h15, 14.45", TodoText.ParseTime("8") == new TimeOnly(8, 0) && TodoText.ParseTime("08:30") == new TimeOnly(8, 30) &&
                TodoText.ParseTime("8h") == new TimeOnly(8, 0) && TodoText.ParseTime("9h15") == new TimeOnly(9, 15) && TodoText.ParseTime("14.45") == new TimeOnly(14, 45));
            Check("hora impossível é recusada", TodoText.ParseTime("25") is null && TodoText.ParseTime("12:70") is null && TodoText.ParseTime("abc") is null);

            // Command line, on the same scratch file.
            Check("--todo add", TodoCommand.Run(["--todo", "add", "Pela linha de comando", "--date", "amanha", "--time", "7h"], path) == 0);
            Check("--todo done pelo começo do texto", TodoCommand.Run(["--todo", "done", "Planejar"], path) == 0);
            Check("--todo com data inválida devolve 2", TodoCommand.Run(["--todo", "add", "x", "--date", "99/99"], path) == 2);
            Check("--todo done inexistente devolve 1", TodoCommand.Run(["--todo", "done", "não existe"], path) == 1);

            var wave = Chime.Build();
            Check("som do lembrete é um WAV válido de menos de 1 s", wave.Length is > 40_000 and < 100_000 && wave[0] == (byte)'R' && wave[8] == (byte)'W', $"{wave.Length} bytes");
            Check("personagem: trabalha com tarefa aberta, descansa sem tarefa, comemora ao marcar",
                OrgVoxelOffice.SelectPose(1, 3, 0, -1) is "write" or "type" && OrgVoxelOffice.SelectPose(0, 0, 0, -1) == "rest" && OrgVoxelOffice.SelectPose(1, 3, 0, 300) == "cheer");
            Check("personagem: lembrete tem prioridade e mostra o despertador", OrgVoxelOffice.SelectPose(1, 3, 5_000, 300, 1_000, 100) == "alarm" && OrgVoxelOffice.SelectPose(1, 3, 5_000, -1, OrgVoxelOffice.AlarmMs, -1) != "alarm");
            Check("personagem: anota enquanto a tarefa é digitada", OrgVoxelOffice.SelectPose(0, 0, 0, -1, -1, 200) == "write" && OrgVoxelOffice.SelectPose(0, 0, 300, -1, -1, 200) == "write-b" && OrgVoxelOffice.SelectPose(0, 0, 0, -1, -1, OrgVoxelOffice.TypingMs) == "rest");
            Check("personagem: comemoração alterna os braços", OrgVoxelOffice.SelectPose(1, 3, 0, 500) == "cheer-b");
            var busy = Enumerable.Range(0, 300).Select(i => OrgVoxelOffice.SelectPose(1, 3, i * 100L, -1)).ToHashSet();
            Check("personagem: com tarefa aberta passa por caneta, pensamento, teclado, piscada e olhar", new[] { "write", "write-b", "think", "type", "type-b", "blink", "look" }.All(busy.Contains), string.Join(",", busy));
            var free = Enumerable.Range(0, 1680).Select(i => OrgVoxelOffice.SelectPose(0, 0, i * 100L, -1)).ToHashSet();
            Check("personagem: sem tarefa toma café, pensa, cochila e se espreguiça", new[] { "rest", "sip", "think", "sleep", "stretch" }.All(free.Contains) && !free.Contains("cheer"), string.Join(",", free));
            Check("personagem: lista concluída é comemorada de tempos em tempos", Enumerable.Range(0, 1680).Any(i => OrgVoxelOffice.SelectPose(3, 3, i * 100L, -1) == "cheer"));
            Check("personagem: nunca parado mais de 9 s com tarefa aberta", Enumerable.Range(0, 300).Select(i => OrgVoxelOffice.SelectPose(1, 3, i * 100L, -1)).Aggregate((Last: "", Run: 0, Max: 0), (s, p) => p == s.Last ? (p, s.Run + 1, Math.Max(s.Max, s.Run + 1)) : (p, 1, s.Max)).Max <= 90);
            Check("arte do personagem embutida", OrgVoxelOffice.HasArt);

            // Goals that fill up, amounts, moving a day, focus minutes.
            Check("valor: 10k, 1,5k, 2.500, R$ 10.000,50, 10 mil, -200", TodoText.ParseAmount("10k") == 10000 && TodoText.ParseAmount("1,5k") == 1500 && TodoText.ParseAmount("2.500") == 2500 &&
                TodoText.ParseAmount("R$ 10.000,50") == 10000.5 && TodoText.ParseAmount("10 mil") == 10000 && TodoText.ParseAmount("-200") == -200 && TodoText.ParseAmount("2.5") == 2.5 && TodoText.ParseAmount("abc") is null);
            Check("valor escrito à brasileira", TodoText.Amount(10000) == "10.000" && TodoText.Amount(1250.5) == "1.250,5", TodoText.Amount(10000) + " " + TodoText.Amount(1250.5));
            var money = store.Add("Faturar no mês", null, target: 10000);
            Check("meta com alvo começa em 0%", money.Measured && money.Percent == 0 && money.DoneOn is null);
            Check("somar não completa antes do alvo", !store.AddProgress(money.Id, 2500, friday) && store.All.First(i => i.Id == money.Id) is { Progress: 2500, Percent: 25, DoneOn: null });
            Check("chegar ao alvo completa a meta uma vez", store.AddProgress(money.Id, 7500, friday) && !store.AddProgress(money.Id, 100, friday) && store.All.First(i => i.Id == money.Id).DoneOn is not null);
            Check("descontar reabre a meta", !store.AddProgress(money.Id, -5000, friday) && store.All.First(i => i.Id == money.Id) is { Progress: 5100, DoneOn: null });
            Check("definir o total com =", store.AddProgress(money.Id, 10000, friday, absolute: true) && store.All.First(i => i.Id == money.Id).Percent == 100);
            Check("meta sem alvo não recebe progresso", !store.AddProgress(goal.Id, 5, friday) && store.All.First(i => i.Id == goal.Id).Progress == 0);
            Check("tarefa com dia não guarda alvo", store.Add("Com dia", friday.AddDays(9), target: 50).Target is null);
            store.MoveTo(later.Id, friday.AddDays(5));
            Check("tarefa anda um dia para frente e volta", store.All.First(i => i.Id == later.Id).Day == friday.AddDays(5) && store.MoveTo(later.Id, friday.AddDays(4)) && store.All.First(i => i.Id == later.Id).Day == friday.AddDays(4));
            store.AddFocus(friday, 25);
            store.AddFocus(friday, 45);
            using (var again = new TodoStore(path, watch: false))
                Check("foco e alvo ficam gravados no arquivo", again.FocusMinutes(friday) == 70 && again.All.First(i => i.Id == money.Id) is { Target: 10000, Progress: 10000 });
            Check("linha de comando: meta com alvo e progresso", TodoCommand.Run(["--todo", "add", "Ler livros", "--date", "meta", "--target", "12"], path) == 0 &&
                TodoCommand.Run(["--todo", "progress", "Ler livros", "3"], path) == 0 && new TodoStore(path, watch: false).All.First(i => i.Text == "Ler livros") is { Target: 12, Progress: 3 });

            // The day of the routine: it turns at 4h, each day keeps its own list, history per day.
            TodoDay.TurnHour = 4;
            var sat = new DateOnly(2026, 11, 22);
            var sun = sat.AddDays(1);
            Check("virada às 4h: 00:30 de domingo ainda é sábado", TodoDay.Of(sun.ToDateTime(new TimeOnly(0, 30))) == sat && TodoDay.Of(sun.ToDateTime(new TimeOnly(4, 0))) == sun);
            using (var days = new TodoStore(Path.Combine(folder, "selftest-todo-dias.json"), watch: false))
            {
                foreach (var old in days.All.ToList()) days.Remove(old.Id);
                var posts = days.Add("Programar posts", sat, new TimeOnly(14, 0));
                var ads = days.Add("Subir campanhas", sat, new TimeOnly(23, 59));
                var skipped = days.Add("Ligar para o contador", sat);
                var water = days.Add("Beber água", sat, null, "daily");
                // Checked at 00:30 of Sunday: still Saturday.
                var lateNight = TodoDay.Of(sun.ToDateTime(new TimeOnly(0, 30)));
                days.Toggle(posts.Id, lateNight);
                days.Toggle(ads.Id, lateNight);
                days.Toggle(water.Id, sat);
                Check("feitas de madrugada não aparecem no domingo", days.Today(sun).All(i => i.Id != posts.Id && i.Id != ads.Id), string.Join(", ", days.Today(sun).Select(i => i.Text)));
                Check("domingo traz a não feita como atrasada", days.Today(sun).Any(i => i.Id == skipped.Id && i.Late(sun)));
                Check("domingo: diária volta desmarcada", days.Today(sun).Any(i => i.Id == water.Id && !i.IsDone(sun)));
                Check("voltar ao sábado mostra o que foi feito", days.On(sat, sun) is var satList && satList.Count == 4 && satList.Count(i => i.IsDone(sat)) == 3,
                    string.Join(", ", days.On(sat, sun).Select(i => i.Text + (i.IsDone(sat) ? "✓" : ""))));
                Check("resumo do sábado: 3 de 4, 1 ficou para depois", days.Summary(sat, sun) == (3, 4, 1), days.Summary(sat, sun).ToString());
                days.Toggle(water.Id, sun);
                Check("diária guarda cada dia marcado", days.All.First(i => i.Id == water.Id) is var w && w.IsDone(sat) && w.IsDone(sun) && !w.IsDone(sun.AddDays(1)));
                days.Toggle(water.Id, sun);
                Check("desmarcar domingo mantém o sábado", days.All.First(i => i.Id == water.Id) is var w2 && w2.IsDone(sat) && !w2.IsDone(sun));
                days.Toggle(skipped.Id, sun);
                Check("atrasada feita no domingo fica em domingo até o dia virar", days.Today(sun).Any(i => i.Id == skipped.Id && i.IsDone(sun)) && days.Today(sun.AddDays(1)).All(i => i.Id != skipped.Id));
                Check("no próprio dia ela aparece feita, com atraso", days.On(sat, sun).First(i => i.Id == skipped.Id) is { DoneLate: true } && days.Summary(sat, sun.AddDays(1)) == (4, 4, 1));
                Check("dia futuro não lista atrasadas", days.On(sun.AddDays(2), sun).All(i => !i.Late(sun)));
                // Reminders follow the routine day: 23:59 of Saturday rings at 23:59, and a miss still rings at 00:30.
                var night = days.Add("Revisar", sat, new TimeOnly(23, 30));
                Check("lembrete 23:30 não toca às 23:00", days.TakeDueReminders(sat.ToDateTime(new TimeOnly(23, 0))).All(i => i.Id != night.Id));
                Check("lembrete perdido toca às 00:30 do dia seguinte", days.TakeDueReminders(sun.ToDateTime(new TimeOnly(0, 30))).Any(i => i.Id == night.Id));
                var dawn = days.Add("Exportar o render", sat, new TimeOnly(1, 0));
                Check("lembrete 01:00 de sábado é na madrugada de domingo", TodoDay.Moment(sat, new TimeOnly(1, 0)) == sun.ToDateTime(new TimeOnly(1, 0)) &&
                    days.TakeDueReminders(sat.ToDateTime(new TimeOnly(23, 50))).All(i => i.Id != dawn.Id));
                Check("'hoje, 9h' escrito à 01:30 vai para a manhã", TodoDay.Normalize(sat, new TimeOnly(9, 0), sun.ToDateTime(new TimeOnly(1, 30))) == sun &&
                    TodoDay.Normalize(sat, new TimeOnly(2, 0), sun.ToDateTime(new TimeOnly(1, 30))) == sat && TodoDay.Normalize(sun, new TimeOnly(9, 0), sun.ToDateTime(new TimeOnly(8, 0))) == sun);
                days.MoveTo(skipped.Id, sun);
                Check("histórico de 120 dias: o resto sai", days.Prune(sat.AddDays(121)) >= 2 && days.All.All(i => i.Id != posts.Id));
            }
            // Review of looking back, old history, "Fazer hoje" after the reminder time.
            var mon = new DateOnly(2026, 11, 23);
            Check("--day: ontem, 22/11 (deste ano), sexta (a última)", TodoText.ParsePastDay("ontem", mon) == mon.AddDays(-1) &&
                TodoText.ParsePastDay("22/11", mon) == new DateOnly(2026, 11, 22) && TodoText.ParsePastDay("25/11", mon) == new DateOnly(2025, 11, 25) &&
                TodoText.ParsePastDay("sexta", mon) == new DateOnly(2026, 11, 20) && TodoText.ParsePastDay("segunda", mon) == mon && TodoText.ParsePastDay("xyz", mon) is null);
            var legacyPath = Path.Combine(folder, "selftest-todo-antigo.json");
            File.WriteAllText(legacyPath, """{"items":[{"id":"w","text":"Beber água","date":"2026-11-01","repeat":"daily","doneOn":"2026-11-22"}]}""");
            using (var legacy = new TodoStore(legacyPath, watch: false))
                Check("arquivo antigo: dias antes do histórico não ficam vermelhos", legacy.Summary(new DateOnly(2026, 11, 20), mon) == (0, 1, 0) &&
                    legacy.Summary(new DateOnly(2026, 11, 22), mon) == (1, 1, 0) && legacy.All[0].KnownOn(new DateOnly(2026, 11, 22)));
            try { File.Delete(legacyPath); } catch (IOException) { }
            // Conference of a broken file never stops the app, and two processes never lose each other's tasks.
            Conference(folder, Check);
            // One that breaks says so in the report, and the next ones still run.
            foreach (var part in new Action[] { () => Turns(folder, Check), () => BrokenFileChecks.Run(folder, Check) })
                try { part(); }
                catch (Exception ex) { Check("a conferência parou no meio: " + ex.GetType().Name, false, ex.Message + " " + ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Checks", StringComparison.Ordinal))?.Trim()); }
            Clicks(folder, Check);
            Masks(folder, Check);
            TodoDay.TurnHour = 0;
            Check("virada à meia-noite: 00:30 já é domingo", TodoDay.Of(sun.ToDateTime(new TimeOnly(0, 30))) == sun);
            TodoDay.TurnHour = 4;
            try { File.Delete(Path.Combine(folder, "selftest-todo-dias.json")); } catch (IOException) { }
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        }
        log.Insert(0, $"Rotina: {passed}/{total} verificações");
        return string.Join(Environment.NewLine, log);
    }

    /// <summary>
    /// Review of a double click on a task's text edits that task and checks nothing (the first click used to
    /// check it, the list reordered and the second click checked and opened the task that moved under the pointer).
    /// </summary>
    private static void Clicks(string folder, Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var path = Path.Combine(folder, "selftest-todo-cliques.json");
        void Clear() { foreach (var f in Directory.GetFiles(folder, "selftest-todo-cliques.json*")) try { File.Delete(f); } catch (IOException) { } }
        try
        {
            Clear();
            var today = TodoDay.Today;
            using var store = new TodoStore(path, watch: false);
            var first = store.Add("Responder os clientes", today);
            var second = store.Add("Academia", today);
            var third = store.Add("Ligar para o contador", today);
            using var form = new TodoForm(store);
            form.ShowTab(0);
            var (changed, editing) = form.TestClicks(first.Id, doubleClick: true);
            Check("duplo clique no texto: abre a edição dessa tarefa e não marca nenhuma", !changed && editing == first.Id,
                $"mudou={changed} editando={(editing == first.Id ? "a mesma" : editing == second.Id ? "OUTRA (Academia)" : editing ?? "nada")}");
            form.ShowTab(0);
            var (single, _) = form.TestClicks(second.Id, doubleClick: false);
            Check("clique simples no texto continua marcando", single && store.All.First(i => i.Id == second.Id).IsDone(today)
                && !store.All.First(i => i.Id == first.Id).IsDone(today) && !store.All.First(i => i.Id == third.Id).IsDone(today));
            form.ShowTab(0);
            var (again, editAgain) = form.TestClicks(third.Id, doubleClick: true);
            Check("duplo clique com a lista já reordenada: só edita a tarefa clicada", !again && editAgain == third.Id);
        }
        finally { Clear(); }
    }

    /// <summary>
    /// The editor's DIA, LEMBRETE and ALVO boxes are masked (29/12/26, 08:30, 10.000) but step aside for words
    /// and suffixes; the task's own text has no mask. A whole day typed as digits is completed before it is read.
    /// </summary>
    private static void Masks(string folder, Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var path = Path.Combine(folder, "selftest-todo-mascaras.json");
        void Clear() { foreach (var f in Directory.GetFiles(folder, "selftest-todo-mascaras.json*")) try { File.Delete(f); } catch (IOException) { } }
        InputMask.TestFocus = true;
        try
        {
            Clear();
            using var store = new TodoStore(path, watch: false);
            using var form = new TodoForm(store);
            TextBox Box(string name) => (TextBox)typeof(TodoForm).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var (text, date, time, target) = (Box("_text"), Box("_date"), Box("_time"), Box("_target"));
            Check("máscara: dia, lembrete e alvo têm máscara; o texto da tarefa não", InputMask.IsMasked(date) && InputMask.IsMasked(time) && InputMask.IsMasked(target) && !InputMask.IsMasked(text));
            foreach (var box in new[] { text, date, time, target }) _ = box.Handle;
            string Typed(TextBox box, string keys) { box.Text = ""; InputMask.TypeForTests(box, keys); return box.Text; }
            string Done(TextBox box) { InputMask.Complete(box); return box.Text; }
            Check("máscara: 291226 no dia vira 29/12/26 e 29/12/2026 antes de ler", Typed(date, "291226") == "29/12/26" && Done(date) == "29/12/2026" &&
                TodoText.ParseDay(date.Text, new DateOnly(2026, 12, 11)) == new DateOnly(2026, 12, 29), date.Text);
            Check("máscara: 2511 no dia continua sem ano", Typed(date, "2511") == "25/11" && Done(date) == "25/11", date.Text);
            Check("máscara: palavras no dia passam como digitadas", Typed(date, "amanhã") == "amanhã" && Typed(date, "sexta") == "sexta");
            Check("máscara: lembrete 830 → 08:30, 8 continua 8, 9h15 continua", Typed(time, "830") == "08:30" && Typed(time, "8") == "8" && Typed(time, "9h15") == "9h15");
            Check("máscara: alvo 10000 → 10.000, 10k e -200 passam", Typed(target, "10000") == "10.000" && TodoText.ParseAmount(target.Text) == 10000 &&
                Typed(target, "10k") == "10k" && Typed(target, "-200") == "-200");
            // Revisão an impossible hour is refused while typing, and three digits are 0h:mm on leaving.
            Check("máscara (revisão): lembrete 24 não vira 02:4x; 130 → 01:30; 143 → 01:43; 160 fica para o leitor recusar",
                Typed(time, "24") == "2" && Typed(time, "130") == "13:0" && Done(time) == "01:30" && TodoText.ParseTime(time.Text) == new TimeOnly(1, 30) &&
                Typed(time, "143") is var _ && Done(time) == "01:43" && Typed(time, "160") is var _ && TodoText.ParseTime(Done(time)) is null, time.Text);
            Check("máscara (revisão): trocar o mês de 29/12/2026 para 11 no dia dá 29/11/2026", ((Func<bool>)(() =>
            {
                date.Text = "29/12/2026";
                date.Select(3, 2);
                InputMask.TypeForTests(date, "11");
                return date.Text == "29/11/2026";
            }))(), date.Text);
            Shots(store);
        }
        finally { InputMask.TestFocus = false; Clear(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr window, int message, nint wParam, nint lParam);
    private static long AskClose(IntPtr window, int message, long wParam, long lParam) => SendMessage(window, message, (nint)wParam, (nint)lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    /// <summary>
    /// Revisão the routine's editor with the masked fields filled, in the folder of QUOTADESK_SHOTS when it is
    /// set (the test's own routine file; the user's is never opened here). 100% as the screen draws it; 150% simulated
    /// (no screen here is at 150%): the window laid out at 1.5 and the boxes' fonts 1.5 times larger, as Windows does.
    /// </summary>
    private static void Shots(TodoStore store)
    {
        var shots = Environment.GetEnvironmentVariable("QUOTADESK_SHOTS");
        if (string.IsNullOrWhiteSpace(shots)) return;
        Directory.CreateDirectory(shots);
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (var scale in new[] { 1f, 1.5f })
        {
            using var form = new TodoForm(store) { StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
            T Field<T>(string name) => (T)typeof(TodoForm).GetField(name, Hidden)!.GetValue(form)!;
            var (when, date, time, target) = (Field<ComboBox>("_when"), Field<TextBox>("_date"), Field<TextBox>("_time"), Field<TextBox>("_target"));
            var screen = Screen.PrimaryScreen!;
            form.Location = new Point(screen.Bounds.X + 60, screen.Bounds.Bottom + 4000);
            form.Show();
            for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(100); }
            var real = form.DeviceDpi / 96f;
            if (Math.Abs(scale - real) > 0.01f)
            {
                typeof(TodoForm).GetMethod("Arrange", Hidden)!.Invoke(form, [scale]);
                foreach (var name in new[] { "_text", "_date", "_time", "_target", "_when", "_repeat", "_add", "_cancel" })
                {
                    var control = Field<Control>(name);
                    control.Font = new Font(control.Font.FontFamily, control.Font.Size * scale / real, control.Font.Style);
                    if (control is TextBox box) typeof(TodoForm).GetMethod("FieldMargin", Hidden)!.Invoke(form, [box]);
                }
                typeof(TodoForm).GetMethod("ArrangeEditor", Hidden)!.Invoke(form, null);
            }
            var pct = (int)Math.Round(scale * 100);
            void Shoot(string name)
            {
                // The first picture can come before the window painted its own parts (black): taken again until it did.
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    form.Refresh();
                    for (var i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(80); }
                    using var bmp = new Bitmap(form.Width, form.Height);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        var dc = g.GetHdc();
                        bool ok;
                        try { ok = PrintWindow(form.Handle, dc, 2); }
                        finally { g.ReleaseHdc(dc); }
                        if (!ok) form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    }
                    if (attempt < 5 && Unpainted(bmp)) continue;
                    bmp.Save(Path.Combine(shots, $"rotina-mascaras-{pct}{(Math.Abs(scale - real) > 0.01f ? "-simulado" : "")}-{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    return;
                }
            }
            when.SelectedIndex = 2;
            date.Text = ""; InputMask.TypeForTests(date, "291226");
            time.Text = ""; InputMask.TypeForTests(time, "830");
            Shoot("dia-e-lembrete");
            InputMask.Complete(date);
            Shoot("dia-completo");
            when.SelectedIndex = 3;
            target.Text = ""; InputMask.TypeForTests(target, "10000");
            Shoot("alvo");
            form.Close();
        }
    }

    /// <summary>A pure black block where the window paints its own dark colours: the picture came before the paint.</summary>
    internal static bool Unpainted(Bitmap bmp)
    {
        foreach (var (x, y) in new[] { (bmp.Width / 2, 12), (bmp.Width - 40, 12), (bmp.Width / 8, bmp.Height / 2), (bmp.Width - 40, bmp.Height - 40) })
            if (bmp.GetPixel(x, y).ToArgb() == Color.Black.ToArgb()) return true;
        return false;
    }
    private static void Conference(string folder, Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var day = TodoDay.Today;
        var path = Path.Combine(folder, "selftest-todo-conferencia.json");
        void Clear() { foreach (var f in Directory.GetFiles(folder, "selftest-todo-conferencia.json*")) try { File.Delete(f); } catch (IOException) { } }
        try
        {
            Clear();
            File.WriteAllText(path, $$"""{"items":[null,{"id":"a","text":"Vale","date":"{{TodoStore.Key(day)}}","repeat":null,"doneDays":[null]},{"id":"b","text":null}],"focus":null}""");
            var original = File.ReadAllText(path);
            using (var store = new TodoStore(path))
            {
                Check("item, texto ou lista nula no arquivo não impede de abrir", store.All.Count == 1 && store.Today(day).Count == 1 && store.FocusMinutes(day) == 0 && store.Progress(day) == (0, 1));
                store.Add("Depois", day);
            }
            var kept = Directory.GetFiles(folder, "selftest-todo-conferencia.json.ilegivel-*");
            Check("arquivo com itens nulos é guardado inteiro antes de gravar", kept.Length == 1 && File.ReadAllText(kept[0]) == original, kept.Length.ToString());
            File.WriteAllText(path, """{"items":null}""");
            using (var store = new TodoStore(path, watch: false)) Check("lista de tarefas nula abre vazia", store.All.Count == 0 && store.Routine().Count == 0);
            File.WriteAllText(path, "{quebrado");
            using (var store = new TodoStore(path, watch: false)) Check("arquivo quebrado abre vazio", store.All.Count == 0);
            Clear();

            // Two stores on one file are what two processes are: each has its own memory.
            using (var app = new TodoStore(path, watch: false))
            using (var command = new TodoStore(path, watch: false))
            {
                var mine = app.Add("Do app", day);
                var other = command.Add("Da linha de comando", day);
                app.Toggle(mine.Id, day);
                Check("duas gravações seguidas não perdem a tarefa da outra", new TodoStore(path, watch: false).All.Count == 2 && app.All.Any(i => i.Id == other.Id && !i.IsDone(day)));
                command.Remove(other.Id);
                app.Add("Mais uma", day);
                Check("tarefa apagada pela outra não volta", app.All.All(i => i.Id != other.Id) && app.All.First(i => i.Id == mine.Id).IsDone(day));
                command.Toggle(mine.Id, day, true);
                Check("marcar o que a outra já marcou não desmarca", new TodoStore(path, watch: false).All.First(i => i.Id == mine.Id).IsDone(day));
            }
            Clear();
            var threads = Enumerable.Range(0, 4).Select(n => new Thread(() =>
            {
                using var own = new TodoStore(path, watch: false);
                for (var i = 0; i < 15; i++) own.Add($"{n}-{i}", day);
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            using (var all = new TodoStore(path, watch: false)) Check("quatro gravando ao mesmo tempo: nenhuma tarefa se perde", all.All.Count == 60 && all.All.Select(i => i.Order).Distinct().Count() == 60, all.All.Count.ToString());

            // The turn: abandoned by a process that died, or held by one that does not let go.
            var abandon = new Thread(() => new Mutex(false, TodoStore.LockName(path)).WaitOne());
            abandon.Start(); abandon.Join();
            using (var store = new TodoStore(path, watch: false))
            {
                store.Add("Depois da queda", day);
                Check("vez abandonada por processo que caiu não trava nem perde", new TodoStore(path, watch: false).All.Any(i => i.Text == "Depois da queda"));
            }
            using (var app = new TodoStore(path))
            {
                using var held = new ManualResetEventSlim();
                using var free = new ManualResetEventSlim();
                var holder = new Thread(() => { using var m = new Mutex(false, TodoStore.LockName(path)); try { m.WaitOne(); } catch (AbandonedMutexException) { } held.Set(); free.Wait(); m.ReleaseMutex(); });
                holder.Start(); held.Wait();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                app.Add("Com a vez presa", day);
                var waited = clock.ElapsedMilliseconds;
                Check("vez presa por outro: o clique não espera e já aparece", waited < 100 && app.All.Any(i => i.Text == "Com a vez presa"), $"{waited} ms");
                Check("vez presa por outro: nada é gravado sem a vez", !app.Flush(1200) && new TodoStore(path, watch: false).All.All(i => i.Text != "Com a vez presa"));
                free.Set(); holder.Join();
                Check("vez devolvida: o que estava pendente é gravado", app.Flush(3000) && new TodoStore(path, watch: false).All.Any(i => i.Text == "Com a vez presa"));
                Thread.Sleep(700);   // let the watcher's own events of the save above go by
                var events = 0;
                app.Changed += () => Interlocked.Increment(ref events);
                app.Add("Minha", day);
                Thread.Sleep(900);
                Check("gravação própria não vira releitura", events == 1, events.ToString());
                // Right after our own save, as "--todo" would: 800 ms of deafness used to lose it.
                app.Add("Minha 2", day);
                TodoCommand.Run(["--todo", "add", "Logo em seguida"], path);
                for (var i = 0; i < 40 && app.All.All(x => x.Text != "Logo em seguida"); i++) Thread.Sleep(50);
                Check("--todo logo após a gravação do app aparece sozinho", app.All.Any(x => x.Text == "Logo em seguida") && events >= 3, events.ToString());
            }
        }
        finally { Clear(); }
    }

    /// <summary>
    /// The other process of the checks below: --selftest-todo-outro &lt;file&gt; segura &lt;ms&gt; &lt;text&gt; (takes the turn, says so with
    /// &lt;file&gt;.pronto, saves a task and lets go after the time) | varias &lt;n&gt; &lt;prefix&gt; | comando &lt;what --todo takes…&gt;.
    /// </summary>
    public static int Other(string[] args)
    {
        var path = Path.GetFullPath(args[1]);
        if (args.Length < 4 || path.Equals(Path.GetFullPath(TodoStore.DefaultPath), StringComparison.OrdinalIgnoreCase)) return 2;
        var today = TodoDay.Today;
        switch (args[2])
        {
            case "segura":
            {
                using var turn = new Mutex(false, TodoStore.LockName(path));
                turn.WaitOne();
                File.WriteAllText(path + ".pronto", "");
                Thread.Sleep(int.Parse(args[3]));
                using (var store = new TodoStore(path, watch: false)) store.Add(args[4], today);
                turn.ReleaseMutex();
                return 0;
            }
            case "varias":
            {
                using var store = new TodoStore(path, watch: false);
                for (var i = 0; i < int.Parse(args[3]); i++) store.Add(args[4] + i, today);
                return 0;
            }
            case "comando": return TodoCommand.Run(["--todo", .. args[3..]], path);
            default: return 2;
        }
    }

    /// <summary>The app and another process writing the same file for real: nobody writes without the turn and nothing is lost.</summary>
    private static void Turns(string folder, Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var day = TodoDay.Today;
        var path = Path.Combine(folder, "selftest-todo-vez.json");
        // So long that the side copy of a save still fits (255 characters) and the ".ilegivel-" one does not: that copy fails.
        var longPath = Path.Combine(folder, "selftest-todo-vez-" + new string('x', 213) + ".json");
        void Clear() { foreach (var f in Directory.GetFiles(folder, "selftest-todo-vez*")) try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        string[] OnDisk() { using var read = new TodoStore(path, watch: false); return read.All.Select(i => i.Text).ToArray(); }
        bool Wait(Func<bool> done, int ms = 10_000) { for (var n = 0; n < ms / 20; n++) { if (done()) return true; Thread.Sleep(20); } return done(); }
        System.Diagnostics.Process Start(params string[] args)
        {
            var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in new[] { "--selftest-todo-outro", path }.Concat(args)) info.ArgumentList.Add(a);
            return System.Diagnostics.Process.Start(info)!;
        }
        int Exit(System.Diagnostics.Process process) { using (process) return process.WaitForExit(30_000) ? process.ExitCode : -1; }
        // Keeps the turn on a thread of this process until the returned action is called.
        Action Hold()
        {
            var (held, free) = (new ManualResetEventSlim(), new ManualResetEventSlim());
            var holder = new Thread(() => { using var m = new Mutex(false, TodoStore.LockName(path)); try { m.WaitOne(); } catch (AbandonedMutexException) { } held.Set(); free.Wait(); m.ReleaseMutex(); }) { IsBackground = true };
            holder.Start(); held.Wait();
            return () => { free.Set(); holder.Join(); };
        }
        try
        {
            Clear();
            // Another process holds the turn for 1.5 s and saves; meanwhile the app is clicked.
            using (var app = new TodoStore(path))
            {
                var base1 = app.Add("Base", day);
                var goal = app.Add("Meta", null, target: 100);
                var gone = app.Add("Vai sair", day);
                Check("dois processos: preparação gravada", app.Flush(5000));
                var other = Start("segura", "1500", "Do outro processo");
                Check("dois processos: o outro pegou a vez", Wait(() => File.Exists(path + ".pronto")));
                long worst = 0;
                T Timed<T>(Func<T> click) { var clock = System.Diagnostics.Stopwatch.StartNew(); var result = click(); worst = Math.Max(worst, clock.ElapsedMilliseconds); return result; }
                var mine = Timed(() => app.Add("Do app", day));
                var marked = Timed(() => app.Toggle(base1.Id, day));
                var again = Timed(() => app.Toggle(mine.Id, day));
                Timed(() => { app.AddFocus(day, 25); return 0; });
                var reached = Timed(() => app.AddProgress(goal.Id, 40, day));
                var copy = app.All.First(i => i.Id == gone.Id);
                var removed = Timed(() => app.Remove(gone.Id));
                Timed(() => { app.Restore(copy); return 0; });
                Timed(() => app.Remove(gone.Id));
                Check("dois processos: nenhum clique passa de 100 ms com a vez presa", worst < 100, worst + " ms");
                Check("dois processos: o clique responde e aparece na hora", marked && again && removed && !reached && app.All.First(i => i.Id == base1.Id).IsDone(day) && app.All.First(i => i.Id == mine.Id).IsDone(day) &&
                    app.All.All(i => i.Id != gone.Id) && app.FocusMinutes(day) == 25 && app.All.First(i => i.Id == goal.Id).Progress == 40);
                Check("dois processos: o arquivo não muda enquanto a vez é do outro", !other.HasExited && OnDisk() is var before && before.Contains("Vai sair") && !before.Contains("Do app"));
                Check("dois processos: o outro gravou", Exit(other) == 0);
                Check("dois processos: o app grava em seguida", app.Flush(5000));
                using var read = new TodoStore(path, watch: false);
                Check("dois processos: as duas gravações ficam, uma vez só", read.All.Select(i => i.Text).Order(StringComparer.Ordinal).SequenceEqual(["Base", "Do app", "Do outro processo", "Meta"]) &&
                    read.FocusMinutes(day) == 25 && read.All.First(i => i.Id == goal.Id).Progress == 40 && read.All.First(i => i.Id == base1.Id).IsDone(day) && read.All.First(i => i.Id == mine.Id).IsDone(day),
                    string.Join(", ", read.All.Select(i => i.Text)));
                Check("dois processos: id, data de criação e ordem são os da criação", read.All.First(i => i.Id == mine.Id) is var kept && kept.CreatedAt == mine.CreatedAt && kept.Order == mine.Order && kept.Date == mine.Date);
                Check("dois processos: a tarefa do outro aparece no app", app.All.Any(i => i.Text == "Do outro processo"));
            }

            Clear();
            using (var app = new TodoStore(path))
            {
                var others = new[] { Start("varias", "15", "a"), Start("varias", "15", "b") };
                for (var i = 0; i < 15; i++) { app.Add("app" + i, day); Thread.Sleep(15); }
                Check("três gravando ao mesmo tempo (dois são processos)", others.All(o => Exit(o) == 0) && app.Flush(5000));
                Check("três gravando ao mesmo tempo: nenhuma tarefa se perde", OnDisk() is { Length: 45 } all && all.Distinct().Count() == 45 && Wait(() => app.All.Count == 45), OnDisk().Length.ToString());
            }

            // The file changes on disk, twice, while changes are pending: they stay, on top, and count once.
            Clear();
            using (var app = new TodoStore(path))
            {
                app.Add("Base", day);
                app.Flush(5000);
                var free = Hold();
                try
                {
                    var mine = app.Add("Pendente", day);
                    app.Toggle(mine.Id, day);
                    app.AddFocus(day, 30);
                    Check("lembrete pendente toca uma vez", app.Add("Lembrete", day, new TimeOnly(23, 0)) is var ring && app.TakeDueReminders(TodoDay.Moment(day, new TimeOnly(23, 1))).Single().Id == ring.Id);
                    foreach (var round in new[] { 1, 2 })
                    {
                        File.WriteAllText(path, $$"""{"items":[{"id":"z{{round}}","text":"De fora {{round}}","date":"{{TodoStore.Key(day)}}"}],"focus":{"{{TodoStore.Key(day)}}":{{round}} } }""");
                        Check($"recarregar {round} não descarta o que está pendente", Wait(() => app.All.Any(i => i.Id == "z" + round)) && app.All.First(i => i.Id == mine.Id).IsDone(day) && app.FocusMinutes(day) == 30 + round);
                    }
                    Check("lembrete pendente não toca de novo depois de recarregar", app.TakeDueReminders(TodoDay.Moment(day, new TimeOnly(23, 1))).Count == 0);
                }
                finally { free(); }
                Check("pendentes são gravados por cima do que veio de fora, uma vez só", app.Flush(5000) && OnDisk().Order(StringComparer.Ordinal).SequenceEqual(["De fora 2", "Lembrete", "Pendente"]) &&
                    new TodoStore(path, watch: false).FocusMinutes(day) == 32, string.Join(", ", OnDisk()));
            }

            // The command line: waits for the turn, and says so when it did not save.
            Clear();
            Check("--todo em outro processo grava", Exit(Start("comando", "add", "Base")) == 0 && OnDisk() is ["Base"]);
            var holding = Start("segura", "1200", "Primeira");
            Check("--todo espera a vez do outro processo", Wait(() => File.Exists(path + ".pronto")) && TodoCommand.Run(["--todo", "add", "Segunda"], path) == 0 && Exit(holding) == 0 && OnDisk() is ["Base", "Primeira", "Segunda"], string.Join(", ", OnDisk()));
            var letGo = Hold();
            var text = File.ReadAllText(path);
            var started = System.Diagnostics.Stopwatch.StartNew();
            var code = Exit(Start("comando", "add", "Sem a vez"));
            Check("--todo sem a vez: até 5 s, saída 3 e nada gravado", code == 3 && started.ElapsedMilliseconds is > 4500 and < 12_000 && File.ReadAllText(path) == text, $"saída {code}, {started.ElapsedMilliseconds} ms");
            letGo();

            // Saving fails (the file cannot be replaced) or reading does.
            using (var app = new TodoStore(path))
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Check("--todo com a gravação falhando: saída 3 e nada meio-gravado", TodoCommand.Run(["--todo", "add", "Não grava"], path) == 3 && TodoCommand.Run(["--todo", "done", "Base"], path) == 3 && TodoCommand.Run(["--todo", "remove", "Base"], path) == 3);
                    using (var sync = new TodoStore(path, watch: false))
                    {
                        var failed = false;
                        try { sync.Add("Não grava", day); } catch (TodoSaveException) { failed = true; }
                        Check("gravação falhando: erro visível e memória como estava", failed && sync.All.Count == 3);
                    }
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    app.Add("Do app", day);
                    var waited = clock.ElapsedMilliseconds;
                    Check("app com a gravação falhando: a tarefa fica na tela", waited < 100 && !app.Flush(800) && app.All.Any(i => i.Text == "Do app"), waited + " ms");
                    Check("gravação falhando não muda o arquivo", File.ReadAllText(path) == text);
                }
                Check("gravação volta a funcionar: a tarefa do app é gravada", app.Flush(6000) && OnDisk().Contains("Do app"));
                Check("gravação falhando: nenhuma cópia lateral sobra", Directory.GetFiles(folder, "selftest-todo-vez.json.*.tmp").Length == 0);
                text = File.ReadAllText(path);
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var list = Path.Combine(folder, "selftest-todo-vez-lista.json");
                    Check("--todo com o arquivo ilegível agora: saída 3", TodoCommand.Run(["--todo", "add", "x"], path) == 3 && TodoCommand.Run(["--todo", "done", "Base"], path) == 3 && TodoCommand.Run(["--todo", "list", list], path) == 3);
                    app.Add("Com o arquivo preso", day);
                    Check("app com o arquivo ilegível: espera", !app.Flush(600) && app.All.Any(i => i.Text == "Com o arquivo preso"));
                }
                Check("arquivo liberado: nada se perdeu", app.Flush(6000) && OnDisk() is var back && back.Contains("Com o arquivo preso") && back.Contains("Base"));
            }

            // Quitting by hand with something not saved: asked, never lost in silence.
            using (var app = new TodoStore(path))
            {
                var asked = 0;
                Check("sair sem pendência não pergunta", app.MayLeaveAsync(() => { asked++; return false; }, 200).GetAwaiter().GetResult() && asked == 0);
                var held = Hold();
                app.Add("Sair com pendência", day);
                Check("sair com pendência: continuar aberto não fecha", !app.MayLeaveAsync(() => { asked++; return false; }, 200).GetAwaiter().GetResult() && asked == 1 && app.Unsaved);
                Check("sair com pendência: sair mesmo assim fecha", app.MayLeaveAsync(() => { asked++; return null; }, 200).GetAwaiter().GetResult() && asked == 2);
                Check("sair com pendência: tentar de novo espera gravar", app.MayLeaveAsync(() => { asked++; held(); return true; }, 4000).GetAwaiter().GetResult() && asked == 3 && !app.Unsaved && OnDisk().Contains("Sair com pendência"));
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    app.Add("Sair com arquivo preso", day);
                    Check("sair com o arquivo preso por outro programa também pergunta", !app.MayLeaveAsync(() => { asked++; return false; }, 400).GetAwaiter().GetResult() && asked == 4);
                }
                // an updater asks to close by window message, and nobody is there to answer a question.
                // A form leaves its message context on this thread, and the waits below would then wait for a message loop that is not here.
                var context = System.Threading.SynchronizationContext.Current;
                using (var panel = new MonitorForm())
                using (var other = new TodoStore(path))
                {
                    var cancelled = 0;
                    panel.MayCloseForUpdate = () => MonitorContext.MayCloseNow(false, other);
                    panel.CloseCancelled = () => cancelled++;
                    var hwnd = panel.Handle;
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        other.Add("Fechar para atualizar", day);
                        Check("atualizador pede para fechar com a Rotina sem gravar: o app recusa", AskClose(hwnd, 0x11, 0, 1) == 0 && other.Unsaved && !panel.IsDisposed);
                        AskClose(hwnd, 0x16, 0, 1);
                        Check("pedido cancelado: o app fica sabendo e continua", cancelled == 1 && !panel.IsDisposed);
                        Check("desligar ou sair do Windows não é recusado", AskClose(hwnd, 0x11, 0, unchecked((long)0x80000000)) != 0 && AskClose(hwnd, 0x11, 0, 0) != 0 && AskClose(hwnd, 0x11, 0, 0x40000001) != 0);
                        AskClose(hwnd, 0x16, 0, 0);   // and Windows gives it up, as it does when another program holds the shutdown
                    }
                    // The same rule for a plain "close" sent by another program (taskkill, an installer), also after a shutdown that Windows gave up.
                    var closes = new List<CloseReason>();
                    void Count(object? sender, FormClosingEventArgs e) { closes.Add(e.CloseReason); e.Cancel = true; }
                    panel.FormClosing += Count;
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        other.Add("Fechar por outro programa", day);
                        AskClose(hwnd, 0x10, 0, 0);
                        Check("outro programa manda fechar com a Rotina sem gravar: o app recusa", closes.Count == 0 && other.Unsaved && !panel.IsDisposed);
                        AskClose(hwnd, 0x11, 0, 0); AskClose(hwnd, 0x16, 0, 0);
                        var before = closes.Count;
                        AskClose(hwnd, 0x10, 0, 0);
                        Check("e continua recusando depois de um desligamento que o Windows cancelou", before == 1 && closes.Count == 1 && !panel.IsDisposed);
                    }
                    Check("gravada a Rotina, o pedido do outro programa volta a valer", other.Flush(6000) && AskClose(hwnd, 0x10, 0, 0) == 0 && closes.Count == 2 && closes[^1] != CloseReason.UserClosing);
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        other.Add("Fechar no X", day);
                        AskClose(hwnd, 0x112, 0xF060, 0);
                        Check("o X do painel segue como antes, mesmo com a Rotina sem gravar", closes.Count == 3 && closes[^1] == CloseReason.UserClosing);
                    }
                    other.Flush(6000);
                    panel.FormClosing -= Count;
                    other.Add("Fechar para atualizar outra vez", day);
                    Check("liberado o arquivo, o atualizador pode fechar e a mudança está gravada", AskClose(hwnd, 0x11, 0, 1) != 0 && !other.Unsaved && OnDisk().Contains("Fechar para atualizar"));
                    Check("com limpeza em andamento, o atualizador espera", !MonitorContext.MayCloseNow(true, other) && MonitorContext.MayCloseNow(false, other) && MonitorContext.MayCloseNow(false, null));
                }
                System.Threading.SynchronizationContext.SetSynchronizationContext(context);
                Check("liberado o arquivo, sai sem perguntar", app.MayLeaveAsync(() => { asked++; return false; }, 6000).GetAwaiter().GetResult() && asked == 4 && OnDisk().Contains("Sair com arquivo preso"));
            }

            // Leaving: what is pending goes to disk; with the turn held, it does not hold the exit.
            using (var app = new TodoStore(path)) app.Add("Ao sair", day);
            Check("ao sair, o pendente é gravado", OnDisk().Contains("Ao sair"));
            var release = Hold();
            var last = new TodoStore(path);
            last.Add("Ao sair com a vez presa", day);
            var leaving = System.Diagnostics.Stopwatch.StartNew();
            last.Dispose();
            Check("ao sair com a vez presa, espera pouco e não grava sem ela", leaving.ElapsedMilliseconds is > 1000 and < 2500 && !OnDisk().Contains("Ao sair com a vez presa"), leaving.ElapsedMilliseconds + " ms");
            release();
            Check("vez devolvida depois de fechar: ainda é gravado", last.Flush(6000) && OnDisk().Contains("Ao sair com a vez presa"));

            // Opened with the file held by another program: read when it is let go, with no click and no change on disk.
            TodoStore late;
            var news = 0;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                late = new TodoStore(path);
                late.Changed += () => Interlocked.Increment(ref news);
                Thread.Sleep(700);   // past the first attempts
                Check("app aberto com o arquivo preso: lista ainda vazia, sem aviso", late.All.Count == 0 && news == 0);
            }
            using (late)
            {
                Check("arquivo liberado: a lista aparece sozinha", Wait(() => late.All.Count > 0 && news > 0, 4000) && late.All.Any(i => i.Text == "Ao sair"), $"{late.All.Count} tarefas, {news} aviso(s)");
                text = File.ReadAllText(path);
                using (var writing = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    writing.Write(System.Text.Encoding.UTF8.GetBytes(text.Replace("Ao sair", "De fora")));
                    writing.Flush(true);
                    Thread.Sleep(900);   // the watcher's event comes and goes with the file still held
                }
                Check("mudança de fora com o arquivo preso aparece quando ele é liberado", Wait(() => late.All.Any(i => i.Text == "De fora"), 4000));
            }
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) late = new TodoStore(path);
            late.Dispose();
            Thread.Sleep(500);
            Check("fechado antes de conseguir ler: não lê mais", late.All.Count == 0);

            // Tasks without an id: the one made up is never that of another task, and the same file gives the same one.
            Clear();
            var today = TodoStore.Key(day);
            File.WriteAllText(path, $$"""{"items":[{"text":"Beber água","date":"{{today}}"}]}""");
            string first;
            using (var app = new TodoStore(path)) { first = app.All.Single().Id; app.Add("Grava", day); }
            File.WriteAllText(path, $$"""{"items":[{"text":"Beber água","date":"{{today}}"},{"id":"{{first}}","text":"Beber água","date":"{{today}}"},{"text":"Outra","date":"{{today}}"}]}""");
            string[] Ids() { using var read = new TodoStore(path, watch: false); return read.All.Select(i => i.Id).ToArray(); }
            Check("tarefa sem id não recebe o id de outra", Ids() is { Length: 3 } ids && ids.Distinct().Count() == 3 && ids[1] == first && ids.SequenceEqual(Ids()), string.Join(", ", Ids()));
            using (var app = new TodoStore(path))
            {
                var twin = app.All[0];
                app.Remove(twin.Id);
                Check("apagar uma das iguais não apaga a outra, e desfazer devolve", app.All.Count == 2 && app.All.Any(i => i.Id == first));
                app.Restore(twin);
                app.Toggle(first, day);
                Check("marcar uma das iguais não marca a outra", app.Flush(5000) && OnDisk().Length == 3 && app.All.Count(i => i.IsDone(day)) == 1 && app.All.First(i => i.Id == first).IsDone(day));
            }

            // Amounts JSON cannot hold must not stop the saves that come after.
            Check("valor grande demais não é número", TodoText.ParseAmount("1e306k") is null && TodoText.ParseAmount("9e307 mil") is null && TodoText.ParseAmount("-1e306k") is null && TodoText.ParseAmount("1e300k") is not null);
            Clear();
            using (var app = new TodoStore(path))
            {
                var goal = app.Add("Enorme", null, target: double.MaxValue);
                app.AddProgress(goal.Id, 1.5e308, day);
                Check("progresso que estoura não altera a meta", !app.AddProgress(goal.Id, 1.5e308, day) && !app.AddProgress(goal.Id, double.NaN, day) && !app.AddProgress(goal.Id, double.PositiveInfinity, day, absolute: true) &&
                    app.All.Single() is { Progress: 1.5e308, DoneOn: null });
                Check("alvo não finito é nenhum alvo", app.Add("Infinita", null, target: double.PositiveInfinity).Target is null && app.Update(goal.Id, "Enorme", null, null, "none", double.PositiveInfinity) && app.All.First(i => i.Id == goal.Id).Target is null);
                app.Update(goal.Id, "Enorme", null, null, "none", double.MaxValue);
                app.AddProgress(goal.Id, 1.5e308, day);
                app.Add("Depois", day);
                Check("e a próxima gravação é feita", app.Flush(5000) && OnDisk().Contains("Depois"));
            }
            text = File.ReadAllText(path);
            Check("--todo com valor que estoura: saída 2 e nada muda", TodoCommand.Run(["--todo", "progress", "Enorme", "1.5e308"], path) == 2 && TodoCommand.Run(["--todo", "progress", "Enorme", "=1e306k"], path) == 2 &&
                TodoCommand.Run(["--todo", "add", "x", "--date", "meta", "--target", "1e306k"], path) == 2 && File.ReadAllText(path) == text);
            File.WriteAllText(path, """{"items":[{"id":"g","text":"À mão","target":1e999,"progress":1e999}]}""");
            Check("valor não finito escrito à mão no arquivo não impede gravar", TodoCommand.Run(["--todo", "add", "Depois"], path) == 0 && OnDisk() is ["À mão", "Depois"]);

            // A broken file whose copy cannot be made is not replaced.
            File.WriteAllText(longPath, "{quebrado");
            Check("cópia .ilegivel falhando: --todo devolve 3 e o original fica", TodoCommand.Run(["--todo", "add", "x"], longPath) == 3 && File.ReadAllText(longPath) == "{quebrado" && TodoCommand.Run(["--todo", "list", path + ".lista"], longPath) == 3);
            using (var app = new TodoStore(longPath))
            {
                app.Add("Depois", day);
                Check("cópia .ilegivel falhando: o app não substitui o original", !app.Flush(1000) && File.ReadAllText(longPath) == "{quebrado" && app.All.Count == 1);
                File.WriteAllText(longPath, """{"items":[]}""");
                Check("arquivo consertado: a tarefa do app é gravada", app.Flush(6000) && new TodoStore(longPath, watch: false).All.Single().Text == "Depois");
            }
        }
        finally { Clear(); }
    }
}
