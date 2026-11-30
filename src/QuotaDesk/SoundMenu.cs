namespace AIUsageMonitor;

/// <summary>
/// The sound's menu, the same on the panel's speaker (right click), on the Central's speaker (right click or
/// keyboard) and in the Central's gear: play or pause, the next track, which track or collection, and the switch and the
/// level of each sound (music, the characters' effects, Habblaud).
/// </summary>
internal static class SoundMenu
{
    /// <param name="menu">The menu (or submenu) the items go into; its look and scale are used.</param>
    /// <param name="hold">The Central: pausing only waits while it is open, without changing the saved setting.</param>
    /// <param name="changed">After any choice (repaint the button that opened it).</param>
    public static void Fill(ToolStrip menu, ToolStripItemCollection items, bool hold, Action changed)
    {
        var channels = SoundChannel.All(hold);
        if (!PanelSound.Available)
        {
            // The music failed; the effects and Habblaud have their own players and stay within reach.
            items.Add(AppMenu.Item(menu, "A música não tocou: tentar de novo", () => { PanelSound.SwitchMusic(true, hold); changed(); }));
            channels.RemoveAll(channel => channel.Id == "music");
            if (channels.Count > 0) items.Add(AppMenu.Separator());
            FillChannels(menu, items, channels, changed);
            return;
        }
        var playing = PanelSound.Playing;
        if (PanelSound.MixerSilent) items.Add(AppMenu.Item(menu, "Devolver o som (zerado no Windows)", () => { PanelSound.Unsilence(); changed(); }));
        items.Add(AppMenu.Heading(menu, "Música"));
        items.Add(AppMenu.Item(menu, playing ? "Pausar a música" : "Tocar a música", () => { PanelSound.SwitchMusic(!playing, hold); changed(); }));
        items.Add(AppMenu.Item(menu, "Próxima música", () => { if (!PanelSound.Playing) PanelSound.SwitchMusic(true, hold); PanelSound.Next(); changed(); },
            PanelSound.NowPlaying is { } playingNow ? "Tocando agora: " + playingNow : null));
        if (PanelSound.NowPlaying is { } title)
        {
            var now = AppMenu.Item(menu, (playing ? "Tocando: " : "Pausada: ") + title, null, dim: true);
            now.Enabled = false;
            items.Add(now);
        }
        var tracks = AppMenu.Submenu(menu, "Escolher a música");
        FillTracks(tracks.DropDown, tracks.DropDownItems, hold, changed);
        items.Add(tracks);
        items.Add(AppMenu.Separator());
        FillChannels(menu, items, channels, changed);
    }

    /// <summary>The switch and the level of each sound; the music's switch is the play item.</summary>
    private static void FillChannels(ToolStrip menu, ToolStripItemCollection items, List<SoundChannel> channels, Action changed)
    {
        foreach (var channel in channels)
        {
            if (channel.Id != "music")
                items.Add(AppMenu.Check(menu, channel.Id == "effects" ? "Efeitos dos personagens" : "Sons do Habblaud", channel.On(), () => { channel.Switch(!channel.On()); changed(); }, channel.Hint));
            var volume = AppMenu.Submenu(menu, channel.Id switch { "music" => "Volume da música: ", "effects" => "Volume dos efeitos: ", _ => "Volume do Habblaud: " } + channel.Level() + "%");
            foreach (var level in new[] { 100, 75, 50, 25, 10 })
                volume.DropDownItems.Add(AppMenu.Radio(volume.DropDown, $"{level}%", Math.Abs(channel.Level() - level) <= 7, () =>
                {
                    if (!channel.On()) channel.Switch(true);
                    channel.SetLevel(level);
                    channel.Sample?.Invoke();
                    changed();
                }));
            items.Add(volume);
        }
    }

    /// <summary>The tracks, one by one, and what plays after them: a collection, or the same one again.</summary>
    public static void FillTracks(ToolStrip menu, ToolStripItemCollection items, bool hold, Action? changed = null)
    {
        foreach (var set in new[] { "game", "lofi" })
        {
            items.Add(AppMenu.Heading(menu, set == "game" ? "Trilhas de jogo" : "Lo-fi"));
            for (var i = 0; i < PanelSound.Catalog.Length; i++)
            {
                if (PanelSound.Catalog[i].Set != set) continue;
                var track = i;
                items.Add(AppMenu.Radio(menu, PanelSound.Catalog[i].Title, PanelSound.Current == i, () => { PanelSound.SwitchMusic(true, hold); PanelSound.Play(track); changed?.Invoke(); }));
            }
        }
        items.Add(AppMenu.Separator());
        var order = AppMenu.Submenu(menu, "Tocar: " + PanelSound.SetLabel(PanelSound.Set));
        foreach (var (id, label) in PanelSound.Sets)
            order.DropDownItems.Add(AppMenu.Radio(order.DropDown, label, PanelSound.Set == id, () => { PanelSound.Set = id; changed?.Invoke(); }));
        items.Add(order);
        items.Add(AppMenu.Check(menu, "Repetir esta música", PanelSound.Repeat, () => { PanelSound.Repeat = !PanelSound.Repeat; changed?.Invoke(); }));
    }
}
