using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// Displays an optional remote Mac beside the local computer. Read over SSH with the key that is already set up (alias "mac" in ~/.ssh/config, BatchMode: never a
/// password prompt), off the window's thread. No password is kept anywhere.
/// </summary>
internal sealed record MacState(bool? Online, PcSnapshot? Pc, DateTimeOffset? LastSeen, string? Problem)
{
    public static readonly MacState Unknown = new(null, null, null, null);
    /// <summary>Answering on port 22, but the reading itself failed (key, timeout, unexpected output).</summary>
    public bool ReadFailed => Online == true && Pc is null && Problem is not null;
}

internal static class MacConfig
{
    public static string Name => CardCatalog.Title("mac", "Mac");
    public const string SshAlias = "mac";
    public static string ExchangeFolder => Environment.GetEnvironmentVariable("QUOTADESK_MAC_EXCHANGE") ?? "";
    public static readonly string SshExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
    private static readonly string SshConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");

    /// <summary>Nothing personal is fixed in the code: the address and the user come from the "Host mac" entry of this
    /// user's ~/.ssh/config (HostName, User); without HostName the alias itself is the address.</summary>
    public static string Host => SshValue("HostName") ?? SshAlias;
    public static string? User => SshValue("User");

    /// <summary>The Mac's T3 page: Settings → PC → "Endereço do T3 do Mac" (AppSettings.MacT3Url) or, when empty, the
    /// Mac's name in Tailscale (MagicDNS, read once from "tailscale status --json" by its address). Null = no "T3 Mac" tab.</summary>
    public static string? T3Url
    {
        get
        {
            try
            {
                var configured = AppSettings.Load().MacT3Url;
                // A bad explicit port must never silently select another account on 443.
                return string.IsNullOrWhiteSpace(configured) ? Detected.Value : Normalize(configured);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        }
    }

    /// <summary>the name of the Mac's T3 tab (AppSettings.MacT3Name); empty = "T3 Mac".</summary>
    public static string T3Name
    {
        get
        {
            try { if (AppSettings.Load().MacT3Name?.Trim() is { Length: > 0 and <= 40 } name) return name; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            return "T3 Mac";
        }
    }

    private static readonly Lazy<string?> Detected = new(DetectT3Url);

    /// <summary>"mac.exemplo.ts.net" or "https://mac.exemplo.ts.net/x" → "https://mac.exemplo.ts.net/"; anything else → null.</summary>
    internal static string? Normalize(string? url)
    {
        var t = url?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.UserInfo.Length == 0 && u.Port > 0 && u.Host.Length > 0 ? u.GetLeftPart(UriPartial.Authority) + "/" : null;
    }

    private static string? DetectT3Url()
    {
        var host = Host;
        var exe = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
            .Select(p => Path.Combine(p, "Tailscale", "tailscale.exe")).FirstOrDefault(File.Exists);
        if (exe is null || host == SshAlias) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "status --json") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 });
            if (p is null) return null;
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(4000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return FindDnsName(read.Result, host) is { } name ? "https://" + name + "/" : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException) { return null; }
    }

    /// <summary>The MagicDNS name (without the final dot) of the peer whose Tailscale address or name is <paramref name="host"/>.</summary>
    internal static string? FindDnsName(string statusJson, string host)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(statusJson);
            if (!doc.RootElement.TryGetProperty("Peer", out var peers) || peers.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            foreach (var peer in peers.EnumerateObject())
            {
                var v = peer.Value;
                var dns = v.TryGetProperty("DNSName", out var d) ? d.GetString()?.TrimEnd('.') : null;
                if (string.IsNullOrEmpty(dns)) continue;
                var ips = v.TryGetProperty("TailscaleIPs", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString()) : [];
                if (ips.Contains(host) || string.Equals(dns, host, StringComparison.OrdinalIgnoreCase) || dns.StartsWith(host + ".", StringComparison.OrdinalIgnoreCase)) return dns;
            }
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    /// <summary>A value of the "Host mac" block of ~/.ssh/config.</summary>
    internal static string? SshValue(string key, string? configText = null)
    {
        try
        {
            if (configText is null) { if (!File.Exists(SshConfig)) return null; configText = File.ReadAllText(SshConfig); }
            var inside = false;
            foreach (var raw in configText.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length == 0 || t.StartsWith('#')) continue;
                var parts = t.Split([' ', '\t', '='], 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts[0].Equals("Host", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("Match", StringComparison.OrdinalIgnoreCase))
                {
                    inside = parts[0].Equals("Host", StringComparison.OrdinalIgnoreCase) && parts.Length > 1
                        && parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(SshAlias, StringComparer.Ordinal);
                    continue;
                }
                if (inside && parts.Length > 1 && parts[0].Equals(key, StringComparison.OrdinalIgnoreCase)) return parts[1].Trim().Trim('"');
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// The card exists only where the Mac does: a "Host mac" entry in this user's SSH config. On a computer without that entry nothing changes. Settings → MacMonitor can still switch it off or on.
    /// </summary>
    public static bool Present(AppSettings settings)
    {
        if (settings.MacMonitor is { } chosen) return chosen;
        try
        {
            var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
            if (!File.Exists(config) || !File.Exists(SshExe)) return false;
            foreach (var line in File.ReadLines(config))
            {
                var t = line.Trim();
                if (!t.StartsWith("Host ", StringComparison.OrdinalIgnoreCase)) continue;
                if (t[5..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(SshAlias, StringComparer.Ordinal)) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }
}

/// <summary>Pause five seconds between visible samples, one minute when hidden. One SSH call per reading.</summary>
internal sealed class MacMonitor : IDisposable
{
    // One shell script, sections marked, so a single connection answers everything (about 1.5 s, most of it top's 1 s sample).
    internal const string Script = """
        echo @@MEM; sysctl -n hw.memsize hw.ncpu
        echo @@CPU; top -l 2 -n 0 -s 1 | grep '^CPU usage' | tail -1
        echo @@VM; vm_stat
        echo @@DF; df -k "$HOME" | tail -1
        echo @@VOLS; df -k 2>/dev/null | grep '^/dev/' | grep ' /Volumes/'
        echo @@GPU; ioreg -r -d 1 -w 0 -c IOAccelerator | grep -o '"Device Utilization %"=[0-9]*' | head -1
        echo @@TEMP; /usr/bin/python3 -c "import ctypes; cf=ctypes.CDLL('/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation'); io=ctypes.CDLL('/System/Library/Frameworks/IOKit.framework/IOKit'); cf.CFNumberCreate.restype=ctypes.c_void_p; cf.CFNumberCreate.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_void_p]; cf.CFStringCreateWithCString.restype=ctypes.c_void_p; cf.CFStringCreateWithCString.argtypes=[ctypes.c_void_p,ctypes.c_char_p,ctypes.c_uint32]; cf.CFDictionaryCreate.restype=ctypes.c_void_p; cf.CFDictionaryCreate.argtypes=[ctypes.c_void_p,ctypes.POINTER(ctypes.c_void_p),ctypes.POINTER(ctypes.c_void_p),ctypes.c_long,ctypes.c_void_p,ctypes.c_void_p]; cf.CFArrayGetCount.restype=ctypes.c_long; cf.CFArrayGetCount.argtypes=[ctypes.c_void_p]; cf.CFArrayGetValueAtIndex.restype=ctypes.c_void_p; cf.CFArrayGetValueAtIndex.argtypes=[ctypes.c_void_p,ctypes.c_long]; cf.CFStringGetCString.restype=ctypes.c_bool; cf.CFStringGetCString.argtypes=[ctypes.c_void_p,ctypes.c_char_p,ctypes.c_long,ctypes.c_uint32]; io.IOHIDEventSystemClientCreate.restype=ctypes.c_void_p; io.IOHIDEventSystemClientCreate.argtypes=[ctypes.c_void_p]; io.IOHIDEventSystemClientSetMatching.argtypes=[ctypes.c_void_p,ctypes.c_void_p]; io.IOHIDEventSystemClientCopyServices.restype=ctypes.c_void_p; io.IOHIDEventSystemClientCopyServices.argtypes=[ctypes.c_void_p]; io.IOHIDServiceClientCopyProperty.restype=ctypes.c_void_p; io.IOHIDServiceClientCopyProperty.argtypes=[ctypes.c_void_p,ctypes.c_void_p]; io.IOHIDServiceClientCopyEvent.restype=ctypes.c_void_p; io.IOHIDServiceClientCopyEvent.argtypes=[ctypes.c_void_p,ctypes.c_int64,ctypes.c_int32,ctypes.c_int64]; io.IOHIDEventGetFloatValue.restype=ctypes.c_double; io.IOHIDEventGetFloatValue.argtypes=[ctypes.c_void_p,ctypes.c_int32]; cs=lambda s:cf.CFStringCreateWithCString(None,s.encode(),0x08000100); k=(ctypes.c_void_p*2)(cs('PrimaryUsagePage'),cs('PrimaryUsage')); v1,v2=ctypes.c_int(0xff00),ctypes.c_int(5); v=(ctypes.c_void_p*2)(cf.CFNumberCreate(None,3,ctypes.byref(v1)),cf.CFNumberCreate(None,3,ctypes.byref(v2))); kd=ctypes.c_void_p.in_dll(cf,'kCFTypeDictionaryKeyCallBacks'); vd=ctypes.c_void_p.in_dll(cf,'kCFTypeDictionaryValueCallBacks'); c=io.IOHIDEventSystemClientCreate(None); io.IOHIDEventSystemClientSetMatching(c,cf.CFDictionaryCreate(None,k,v,2,ctypes.byref(kd),ctypes.byref(vd))); sv=io.IOHIDEventSystemClientCopyServices(c); pk=cs('Product'); b=ctypes.create_string_buffer(128); [print(f'{b.value.decode()}\t{t:.1f}') for i in range(cf.CFArrayGetCount(sv) if sv else 0) if (s:=cf.CFArrayGetValueAtIndex(sv,i)) and (p:=io.IOHIDServiceClientCopyProperty(s,pk)) and cf.CFStringGetCString(p,b,128,0x08000100) and (e:=io.IOHIDServiceClientCopyEvent(s,15,0,0)) and 5<(t:=io.IOHIDEventGetFloatValue(e,15<<16))<130]" 2>/dev/null || true
        echo @@TOP; ps -U "$(id -un)" -o pid=,pcpu=,rss=,etime=,args= -r | head -8 | cut -c1-300
        echo @@HEAVY; ps -U "$(id -un)" -o pid=,pcpu=,rss=,etime=,args= | grep -Ei 'ffmpeg|blender|headless|remotion' | grep -v grep | cut -c1-300
        /usr/bin/python3 -I - <<'QD_SENSOR' 2>/dev/null || true
        import pwd,time,json,os,stat,subprocess,datetime
        from pathlib import Path
        def entry(path):
            try:
                # Only regular files from the gate. Never follow links or block on a FIFO.
                fd=os.open(path,os.O_NOFOLLOW|os.O_RDONLY|os.O_NONBLOCK)
                with os.fdopen(fd,'rb') as f:
                    if stat.S_ISREG(os.fstat(fd).st_mode):
                        data=json.loads(f.read(8192))
                        if isinstance(data,dict):return data
            except (OSError,ValueError,RecursionError):pass
            return {}
        def shared_workers(root,env):
            # Only gate participants. Never request another user's arguments, files or project names.
            # People are matched by uid (a number is never shortened by ps), a name is checked
            # before it is printed, "me <Who>" tells the reader which row is its own, and the lines are cut only at
            # '\n' (ps under LC_ALL=C writes any other control character of a program's name as text, e.g. \012).
            # What crosses between accounts is only: who, start, ffmpeg|blender.
            import pwd,re
            lock=(root/'portao.lock').lstat()
            if not stat.S_ISREG(lock.st_mode):return
            names={pwd.getpwuid(lock.st_uid).pw_name}
            acl=subprocess.check_output(['/bin/ls','-lde',str(root/'portao.lock')],env=env,text=True,errors='replace',timeout=2)
            for line in acl.split('\n')[1:]:
                m=re.fullmatch(r'\s*\d+: user:([A-Za-z0-9_-]{1,32}) (?:inherited )?allow (\S+)',line)
                if m and {'read','write'}<=set(m[2].split(',')):names.add(m[1])
            people={}
            for name in names:
                if not re.fullmatch(r'[A-Za-z0-9_-]{1,32}',name):continue
                try:people[str(pwd.getpwnam(name).pw_uid)]=name.capitalize()
                except KeyError:pass
            me=people.get(str(os.getuid()))
            if me is None:return
            print('me',me)
            rows=subprocess.check_output(['/bin/ps','-A','-o','uid=,pcpu=,lstart=,comm='],env=env,text=True,errors='replace',timeout=3)
            active={}
            now=time.time()
            for line in rows.split('\n'):
                row=line.split(None,7)
                if len(row)!=8 or row[0] not in people:continue
                engine=row[7].rsplit('/',1)[-1].lower()
                if engine not in ('ffmpeg','blender'):continue
                try:
                    cpu=float(row[1])
                    born=int(time.mktime(time.strptime(' '.join(row[2:7]),'%a %b %d %H:%M:%S %Y')))
                except (ValueError,OverflowError):continue
                if not cpu>=0 or not 0<born<=now+1:continue
                # The same tolerance as the reader's own card (Detect keeps a quiet ffmpeg it saw
                # in the reading before). There is no memory here and ps gives the CPU of this instant (an encoder
                # fed frame by frame sits near 0% between two frames), so an ffmpeg counts from 5% CPU or, at any
                # CPU, once it is ten seconds old. Blender only from one full core: without its arguments a render
                # in the background cannot be told from the open app (a dip under the cut is bridged by the reader).
                if not (cpu>=100 if engine=='blender' else cpu>=5 or now-born>=10):continue
                key=(people[row[0]],engine)
                active[key]=min(born,active.get(key,born))
            for (who,engine),born in sorted(active.items(),key=lambda x:(x[1],x[0])):
                print('worker',who,born,engine)
        def gate(root):
            if root.is_symlink() or not root.is_dir():return
            env=dict(os.environ,LC_ALL='C',LANG='C')
            try:shared_workers(root,env)
            except (OSError,ValueError,KeyError,subprocess.SubprocessError):pass
            wait=root/'fila'
            tickets=[] if wait.is_symlink() else sorted(wait.glob('*.json'))
            if not tickets and not (root/'dono.json').exists():return
            processes={}
            for line in subprocess.check_output(['/bin/ps','-A','-o','pid=,uid=,lstart='],env=env,text=True,timeout=3).splitlines():
                row=line.split(None,2)
                if len(row)==3:processes[row[0]]=row[1:]
            seen=set()
            for i,path in enumerate([root/'dono.json']+tickets):
                try:
                    item=entry(path)
                    pid=str(int(item['pid']))
                    uid,start=processes[pid]
                    if path.lstat().st_uid!=int(uid):continue
                    user=pwd.getpwuid(int(uid)).pw_name
                    born=time.mktime(time.strptime(start.strip(),'%a %b %d %H:%M:%S %Y'))
                    if pid in seen or abs(int(item['criado'])-born)>1:continue
                    since=float(item['desde'])
                    if not born-2<=since<=time.time()+1:continue
                    seen.add(pid)
                    owner=user.capitalize() if user.isascii() and user.replace('-','').replace('_','').isalnum() and len(user)<=32 else 'Outro'
                    if i or item.get('state')=='waiting':
                        print('wait',owner)
                        continue
                    if item.get('state','running')!='running':continue
                    print('active',owner,int(since))
                    folder=root/'render-status'
                    if folder.is_symlink():continue
                    report=folder/('portao-'+pid+'.json')
                    if report.lstat().st_uid!=int(uid):continue
                    status=entry(report)
                    if status.get('state')!='running':continue
                    started=datetime.datetime.fromisoformat(status['startedAt']).timestamp()
                    if not since-2<=started<=time.time()+2:continue
                    updated=datetime.datetime.fromisoformat(status['updatedAt']).timestamp()
                    if not max(started-2,time.time()-180)<=updated<=time.time()+2:continue
                    pct=float(status['progress'])
                    eta=status.get('etaSeconds')
                    if not 0<=pct<=1:continue
                    if not isinstance(eta,(float,int)) or not 0<=eta<=31536000:eta=None
                    print('progress',pct,eta if eta is not None else '-')
                except (KeyError,ValueError,TypeError,OverflowError,OSError):continue
        print('@@GATE')
        try:
            config=Path.home()/'.config'/'quotadesk'/'render-queue.json'
            location=entry(config).get('directory')
            if isinstance(location,str) and Path(location).is_absolute():gate(Path(location))
        except Exception:pass
        print('@@GPUTEMP')
        import ctypes as C,struct
        def sensors():
            lib=C.CDLL('/System/Library/Frameworks/IOKit.framework/IOKit')
            lib.IOServiceMatching.restype=C.c_void_p
            service=lib.IOServiceGetMatchingService(0,C.c_void_p(lib.IOServiceMatching(b'AppleSMC')))
            if not service:return {}
            conn=C.c_uint32()
            code=lib.IOServiceOpen(service,C.c_uint32.in_dll(C.CDLL(None),'mach_task_self_'),0,C.byref(conn))
            lib.IOObjectRelease(service)
            if code:return {}
            def read(key,cmd,size=0):
                data=C.create_string_buffer(80)
                struct.pack_into('<I',data,0,int.from_bytes(key.encode(),'big'))
                struct.pack_into('<I',data,28,size)
                data[42]=cmd
                out=C.create_string_buffer(80)
                length=C.c_size_t(80)
                if lib.IOConnectCallStructMethod(conn,2,data,C.c_size_t(80),out,C.byref(length)) or length.value!=80 or out.raw[40]:return None
                return out.raw
            values={}
            try:
                for k in 'Tg1U Tg1k Tg0K Tg0L Tg0d Tg0e Tg0j Tg0k Tg0G Tg0H'.split():
                    info=read(k,9)
                    if info is None or info[32:36]!=b' tlf' or struct.unpack_from('<I',info,28)[0]!=4:continue
                    result=read(k,5,4)
                    if result is not None:
                        v=struct.unpack_from('<f',result,48)[0]
                        if 5<v<130:values[k]=round(v,1)
            finally:lib.IOServiceClose(conn)
            return values
        try:
            if subprocess.check_output(['/usr/sbin/sysctl','-n','machdep.cpu.brand_string'],text=True,timeout=2).strip()=='Apple M4 Pro':
                values=sensors()
                if values:print(round(sum(values.values())/len(values),1))
        except Exception:pass
        QD_SENSOR
        echo @@END
        """;

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly PcAlerts _alerts = new();
    private HashSet<string> _heavySeen = [];
    private DateTimeOffset? _lastSeen;
    private int _misses;

    public MacState Current { get; private set; } = MacState.Unknown;
    public event Action? Changed;
    public event Action<string, string, bool>? Notice;
    public Func<PcLimits>? LimitsProvider { get; set; }
    public Func<bool>? NotifyAlertsProvider { get; set; }
    /// <summary>A window shows the card: read every 15 s instead of every minute.</summary>
    public bool Foreground { get => _foreground; set { if (_foreground == value) return; _foreground = value; if (value) Poke(); } }
    private volatile bool _foreground;

    private readonly string _host, _alias;

    /// <summary>Host and alias are the Mac's; checks pass an address that does not answer to see the offline card.</summary>
    public MacMonitor(string? host = null, string alias = MacConfig.SshAlias)
    {
        (_host, _alias) = (host ?? MacConfig.Host, alias);
        _ = Task.Run(LoopAsync);
    }

    /// <summary>One line per value, as the card shows them (written next to the --snapshot).</summary>
    public static string Describe(MacState s)
    {
        if (s.Online is null) return "Mac: lendo";
        if (s.Online == false) return $"Mac: OFFLINE ({s.Problem}); última leitura: {s.LastSeen?.ToString("dd/MM HH:mm:ss") ?? "nenhuma"}";
        if (s.Pc is not { } pc) return $"Mac: online, sem leitura ({s.Problem})";
        var disk = pc.Disks.FirstOrDefault();
        var lines = new List<string>
        {
            $"Mac: online, {pc.Verdict}",
            $"CPU {pc.CpuPercent:0.0}%" + (pc.CpuTempC is { } ct ? $" · {ct:0}°C" : ""),
            $"GPU {(pc.GpuPercent is { } g ? $"{g:0}%" : "--")}",
            $"RAM {pc.RamUsedGb:0.0}/{pc.RamTotalGb:0} GB",
            $"SSD {(disk is null ? "--" : $"{disk.FreeGb:0.0} GB livres de {disk.TotalGb:0.0}")}"
        };
        lines.AddRange(pc.Disks.Skip(1).Select(d => $"{d.Letter} {d.FreeGb:0.0} GB livres de {d.TotalGb:0.0}"));
        if (pc.GpuTempC is { } temp) lines.Add($"Temperatura GPU (média SMC) {temp:0}°C");
        if (pc.GateOutsiders.Count > 0) lines.Add("Fora da fila · " + string.Join(", ", pc.GateOutsiders));
        if (pc.GateQueue.Count > 0) lines.Add("Fila de renderização · " + string.Join(" → ", pc.GateQueue));
        lines.Add($"Tarefa: {(pc.Task is { } t ? $"{t.Label} · {t.Process} {t.Title}" : "nenhuma no momento")}");
        lines.Add("Top: " + string.Join(", ", pc.TopCpu.Select(p => $"{p.Name} {p.CpuPercent:0.0}%")));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Read now (a button was used, the panel opened).</summary>
    public void Poke() { if (_wake.CurrentCount == 0) _wake.Release(); }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var next = await ReadOnceAsync(_stop.Token).ConfigureAwait(false);
                if (next != Current) { Current = next; Changed?.Invoke(); }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { ErrorLog.Write("mac", ex); }
            try { await _wake.WaitAsync(Foreground ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60), _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<MacState> ReadOnceAsync(CancellationToken token)
    {
        if (!await PortOpenAsync(_host, 22, TimeSpan.FromSeconds(3), token).ConfigureAwait(false))
        {
            // One missed answer is often a hiccup of the tunnel: the second one in a row is "offline".
            if (++_misses < 2 && Current.Online == true) return Current;
            return new MacState(false, null, _lastSeen, "o Mac não responde");
        }
        _misses = 0;
        var (ok, output, error) = await RunSshAsync(Script, TimeSpan.FromSeconds(20), token, _alias).ConfigureAwait(false);
        if (!ok) return new MacState(true, null, _lastSeen, error);
        var pc = Parse(output, DateTimeOffset.Now, _heavySeen, out var seen);
        _heavySeen = seen;
        if (pc is null) return new MacState(true, null, _lastSeen, "leitura incompleta do Mac");
        var limits = LimitsProvider?.Invoke() ?? new PcLimits(85, 97, 90, 50);
        var active = _alerts.Update(limits, pc.CpuTempC, pc.GpuTempC, pc.RamPercent, null, pc.Disks, pc.At, out var toNotify,
            rendering: pc.Task is { Kind: TaskKind.Render or TaskKind.Export });
        if (NotifyAlertsProvider?.Invoke() == true)
            foreach (var alert in toNotify)
                Notice?.Invoke($"{MacConfig.Name} · {alert.Title}", alert.Text, true);
        if (active.Count > 0)
        {
            var merged = pc.Alerts.Concat(active.Where(a => a.Key != "disk" || pc.Alerts.All(x => x.Key != "disk"))).ToList();
            pc = pc with { Alerts = merged, Verdict = PcSnapshot.Judge(pc.CpuPercent, pc.GpuPercent, pc.RamPercent, pc.Task, merged) };
        }
        _lastSeen = pc.At;
        return new MacState(true, pc, _lastSeen, null);
    }

    internal static async Task<bool> PortOpenAsync(string host, int port, TimeSpan timeout, CancellationToken token)
    {
        using var client = new TcpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try { await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false); return client.Connected; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    internal static async Task<(bool Ok, string Output, string Error)> RunSshAsync(string script, TimeSpan timeout, CancellationToken token, string alias = MacConfig.SshAlias)
    {
        var info = new ProcessStartInfo(MacConfig.SshExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            // the script goes in as UTF-8 (the Mac's shell reads UTF-8); the default would be the PC's code page, which turned "ESTÁ" into other bytes.
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in new[] { "-o", "BatchMode=yes", "-o", "ConnectTimeout=5", "-o", "ServerAliveInterval=5", "-o", "ServerAliveCountMax=2", alias, "sh -s" })
            info.ArgumentList.Add(a);
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return (false, "", "ssh.exe não abriu"); }
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await process.StandardInput.WriteAsync(script.Replace("\r\n", "\n") + "\n").ConfigureAwait(false);
            process.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(timeout);
            try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return (false, "", "o Mac demorou a responder");
            }
            var output = await stdout.ConfigureAwait(false);
            var error = (await stderr.ConfigureAwait(false)).Trim();
            if (process.ExitCode == 255) return (false, output, error.Contains("Permission denied", StringComparison.Ordinal) ? "SSH recusou a chave" : "SSH não conectou");
            return (output.Contains("@@END", StringComparison.Ordinal), output, process.ExitCode == 0 ? "" : $"SSH terminou com {process.ExitCode}");
        }
        finally
        {
            if (!process.HasExited) try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
    }

    // ---------------------------------------------------------------- parsing (pure, checked by MacChecks)

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal static Dictionary<string, List<string>> Sections(string output)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            if (raw.StartsWith("@@", StringComparison.Ordinal)) { map[raw[2..].Trim()] = current = []; continue; }
            current?.Add(raw);
        }
        return map;
    }

    /// <summary>One process line of ps: pid, %CPU (of one core), RSS in KB, elapsed, command line.</summary>
    internal sealed record MacProc(int Pid, double Cpu, double RssKb, TimeSpan Elapsed, string Args)
    {
        public string Name
        {
            get
            {
                // Apps: the bundle's name ("/Applications/WhatsApp 2.app/Contents/..." has a space inside the path).
                var app = Args.IndexOf(".app/", StringComparison.Ordinal);
                if (app > 0 && Args.StartsWith('/'))
                    return Args[(Args.LastIndexOf('/', app) + 1)..app];
                var first = Args.Split(' ', 2)[0];
                var slash = first.LastIndexOf('/');
                return slash >= 0 ? first[(slash + 1)..] : first;
            }
        }
    }

    internal static MacProc? ParseProc(string line)
    {
        var parts = line.Trim().Split((char[]?)null, 5, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5 || !int.TryParse(parts[0], NumberStyles.Integer, Inv, out var pid)) return null;
        if (!double.TryParse(parts[1].Replace(',', '.'), NumberStyles.Float, Inv, out var cpu)) return null;
        double.TryParse(parts[2], NumberStyles.Float, Inv, out var rss);
        return new MacProc(pid, cpu, rss, Etime(parts[3]), parts[4].Trim());
    }

    /// <summary>ps's elapsed time: [[dd-]hh:]mm:ss.</summary>
    internal static TimeSpan Etime(string text)
    {
        var days = 0;
        var dash = text.IndexOf('-');
        if (dash > 0) { int.TryParse(text[..dash], out days); text = text[(dash + 1)..]; }
        var bits = text.Split(':').Select(b => int.TryParse(b, out var v) ? v : 0).Reverse().ToArray();
        var seconds = (bits.Length > 0 ? bits[0] : 0) + (bits.Length > 1 ? bits[1] * 60 : 0) + (bits.Length > 2 ? bits[2] * 3600 : 0);
        return TimeSpan.FromDays(days) + TimeSpan.FromSeconds(seconds);
    }

    private static string? FileArg(string args, params string[] extensions)
    {
        foreach (var token in System.Text.RegularExpressions.Regex.Matches(args, @"""[^""]*""|'[^']*'|[^\s]+").Select(m => m.Value).Reverse())
        {
            var clean = token.Trim('"', '\'');
            if (extensions.Any(e => clean.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                return Path.GetFileNameWithoutExtension(clean.Replace('\\', '/').Split('/')[^1]);
        }
        return null;
    }

    /// <summary>
    /// The render the Mac is doing, from its processes. A process only counts when it is working (some CPU) or was already
    /// seen in the reading before; plain heavy use counts after two readings in a row, like on the PC.
    /// </summary>
    internal static HeavyTask? Detect(IReadOnlyList<MacProc> heavy, IReadOnlyList<MacProc> top, int cores, DateTimeOffset now, HashSet<string> before, HashSet<string> seen)
    {
        HeavyTask? found = null;
        foreach (var p in heavy.OrderByDescending(p => p.Cpu))
        {
            var args = p.Args;
            var name = p.Name;
            var lower = args.ToLowerInvariant();
            (TaskKind Kind, string Label, string Process, string? Title)? hit = null;
            if (name.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase))
                hit = (TaskKind.Render, "Renderizando", "ffmpeg", FileArg(args, ".mp4", ".mov", ".mkv", ".webm", ".m4v"));
            else if (name.StartsWith("blender", StringComparison.OrdinalIgnoreCase) && (lower.Contains(" -b") || lower.Contains("--background")))
                hit = (TaskKind.Render, "Renderizando", "Blender", FileArg(args, ".blend"));
            else if (lower.Contains("remotion") && lower.Contains("render"))
                hit = (TaskKind.Render, "Renderizando", "Remotion", null);
            else if (lower.Contains("--headless") && (lower.Contains("chrom") || lower.Contains("headless_shell")) && !lower.Contains("--type="))
                hit = (TaskKind.Render, "Renderizando quadros", "Chrome headless", null);
            if (hit is not { } h) continue;
            var key = h.Process + ":" + p.Pid;
            if (p.Cpu < 5 && !before.Contains(key)) { seen.Add(key); continue; }
            seen.Add(key);
            found ??= new HeavyTask(h.Kind, h.Label, h.Process, "Mac", now - p.Elapsed, h.Title);
        }
        if (found is not null) return found;
        // Anything else using three cores or more, two readings in a row.
        foreach (var p in top.Where(p => p.Cpu >= 300 && p.Args.Length > 0))
        {
            var key = "heavy:" + p.Pid;
            seen.Add(key);
            if (before.Contains(key)) return new HeavyTask(TaskKind.Heavy, "Tarefa pesada", p.Name, "Mac", now - p.Elapsed);
        }
        return null;
    }

    internal static PcSnapshot? Parse(string output, DateTimeOffset now, HashSet<string> before, out HashSet<string> seen)
    {
        seen = [];
        var s = Sections(output);
        if (!s.TryGetValue("MEM", out var mem) || mem.Count < 2 || !long.TryParse(mem[0].Trim(), out var memBytes) || !int.TryParse(mem[1].Trim(), out var cores)) return null;
        var totalGb = memBytes / 1024d / 1024 / 1024;

        // "CPU usage: 3.12% user, 5.3% sys, 91.56% idle": the second sample of top, over one second.
        double cpu = 0;
        if (s.TryGetValue("CPU", out var cpuLines) && cpuLines.FirstOrDefault(l => l.Contains("idle", StringComparison.Ordinal)) is { } cpuLine)
        {
            var idle = cpuLine.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.EndsWith("idle", StringComparison.Ordinal));
            if (idle is not null && double.TryParse(idle.Split('%')[0], NumberStyles.Float, Inv, out var idlePct)) cpu = Math.Clamp(100 - idlePct, 0, 100);
        }
        else return null;

        // Memory as Activity Monitor's "Memória usada": app memory (anonymous − purgeable) + wired + compressed.
        double usedGb = 0;
        if (s.TryGetValue("VM", out var vm))
        {
            long page = 16384;
            var pages = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var line in vm)
            {
                if (line.Contains("page size of", StringComparison.Ordinal))
                {
                    var digits = new string(line.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
                    if (long.TryParse(digits, out var p)) page = p;
                    continue;
                }
                var colon = line.IndexOf(':');
                if (colon < 0) continue;
                if (long.TryParse(line[(colon + 1)..].Trim().TrimEnd('.'), out var n)) pages[line[..colon].Trim().Trim('"')] = n;
            }
            long P(string key) => pages.TryGetValue(key, out var v) ? v : 0;
            var app = Math.Max(0, P("Anonymous pages") - P("Pages purgeable"));
            usedGb = (app + P("Pages wired down") + P("Pages occupied by compressor")) * (double)page / 1024 / 1024 / 1024;
        }
        if (usedGb <= 0) return null;

        // The working volume (Data), in the Mac's own units (Finder counts 1 GB = 1000³ bytes).
        var disks = new List<DiskReading>();
        if (s.TryGetValue("DF", out var df) && df.FirstOrDefault(l => l.Trim().Length > 0) is { } dfLine)
        {
            var parts = dfLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4 && long.TryParse(parts[1], out var blocks) && long.TryParse(parts[3], out var avail))
                disks.Add(new DiskReading("SSD", blocks * 1024d / 1e9, avail * 1024d / 1e9, null, null, null));
        }
        // the external drive plugged into the Mac shows under the SSD. Only local /dev volumes
        // (the exchange folder is a network share), one line per drive; Macintosh HD itself is not under /Volumes in df.
        if (s.TryGetValue("VOLS", out var vols))
            foreach (var line in vols)
            {
                var f = line.Split((char[]?)null, 9, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 9 || !long.TryParse(f[1], out var vb) || !long.TryParse(f[3], out var va) || vb <= 0) continue;
                disks.Add(new DiskReading("HD", vb * 1024d / 1e9, va * 1024d / 1e9, null, null, null));
            }

        double? gpu = null;
        if (s.TryGetValue("GPU", out var gpuLines) && gpuLines.FirstOrDefault(l => l.Contains('=')) is { } gpuLine &&
            double.TryParse(gpuLine.Split('=')[^1].Trim(), NumberStyles.Float, Inv, out var g)) gpu = Math.Clamp(g, 0, 100);

        var cpuTempC = ParseTemp(s.TryGetValue("TEMP", out var tempLines) ? tempLines : null);

        var top = (s.TryGetValue("TOP", out var t) ? t : []).Select(ParseProc).OfType<MacProc>().ToList();
        var heavy = (s.TryGetValue("HEAVY", out var h) ? h : []).Select(ParseProc).OfType<MacProc>().ToList();
        var task = Detect(heavy, top, Math.Max(1, cores), now, before, seen);
        string? owner = null, me = null;
        var queue = new List<string>();
        var workers = new List<GateWorker>();
        var local = task;
        if (s.TryGetValue("GATE", out var gate))
        {
            foreach (var row in gate)
            {
                var parts = row.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (parts[0] == "progress" && parts.Length == 3 && owner is not null && task is not null)
                {
                    if (double.TryParse(parts[1], NumberStyles.Float, Inv, out var fraction) && fraction is >= 0 and <= 1)
                        task = task with { Progress = fraction,
                            Eta = double.TryParse(parts[2], NumberStyles.Float, Inv, out var eta) && eta is >= 0 and <= 31536000
                                ? TimeSpan.FromSeconds(eta) : null };
                    continue;
                }
                if (!GateName(parts[1])) continue;
                if (parts[0] == "wait" && parts.Length == 2) queue.Add(parts[1]);
                if (parts[0] == "me" && parts.Length == 2) me = parts[1];
                if (parts[0] == "worker" && workers.Count < MaxWorkers && Worker(parts, now) is { } worker) workers.Add(worker);
                if (parts[0] != "active" || parts.Length != 3 || !long.TryParse(parts[2], out var sec)
                    || sec <= 0 || sec > now.ToUnixTimeSeconds() + 90) continue;
                owner = parts[1];
                task = new HeavyTask(TaskKind.Render, "Render · " + owner, "fila", MacConfig.Name,
                    DateTimeOffset.FromUnixTimeSeconds(sec), FromScript: true);
            }
        }
        Hold(workers, now, before, seen);
        // A render that did not go through the gate. With nobody holding the gate, the oldest
        // worker is shown as the one rendering, on both accounts' cards; the others come after it like the queue.
        var (outside, also) = (false, (IReadOnlyList<string>)[]);
        if (Outside(owner, workers, me, local) is { } seenOutside)
        {
            also = seenOutside.Also;
            if (seenOutside.First is { } first)
            {
                (owner, outside) = (first.Who, true);
                // The reader's own render keeps what its own processes say (file, the script's percentage); another
                // account's is only a name, a start and an engine: no title, no percentage.
                if (!(SameName(first.Who, me) && local is { Kind: TaskKind.Render or TaskKind.Export }))
                    task = new HeavyTask(TaskKind.Render, "Render · " + first.Who, first.Engine == "blender" ? "Blender" : "ffmpeg", MacConfig.Name, first.Since);
            }
        }
        // The reader's own render that no row lists (a tool the script does not list, an engine under its cut at this
        // instant, only the script's report): with nobody at the gate's turn it carries the reader's name like the
        // row would ("ANA | Render fora da fila · 3min"), so both accounts' cards read the same; the task stays
        // what the reader's own processes say (file, the script's percentage).
        else if (OwnOutside(owner, me, local)) (owner, outside) = (me, true);
        double? gpuTemp = s.TryGetValue("GPUTEMP", out var temperatures)
            && double.TryParse(temperatures.FirstOrDefault(), NumberStyles.Float, Inv, out var sensor)
            && sensor is > 5 and < 130 ? sensor : null;
        var share = (double c) => c / Math.Max(1, cores);   // ps counts one core as 100%
        var topCpu = top.Where(p => p.Cpu >= 1).GroupBy(p => p.Name)
            .Select(gr => new ProcUse(gr.Key, gr.Count(), share(gr.Sum(p => p.Cpu)), gr.Sum(p => p.RssKb) / 1024, 0))
            .OrderByDescending(p => p.CpuPercent).Take(5).ToList();
        var ramPercent = totalGb <= 0 ? 0 : usedGb / totalGb * 100;
        var alerts = new List<PcAlert>();
        if (disks.FirstOrDefault() is { FreeGb: < 30 } low) alerts.Add(new PcAlert("disk", "Pouco espaço", $"SSD do Mac com {PcText.Gb(low.FreeGb)} GB livres"));
        var verdict = PcSnapshot.Judge(cpu, gpu, ramPercent, task, alerts);
        return new PcSnapshot(now, cpu, null, cpuTempC, gpu is not null, "Mac", gpu, gpuTemp, null, null, null, 0,
            usedGb, totalGb, disks, null, null, topCpu, [], [], task, alerts, verdict) { GateOwner = owner, GateQueue = queue, GateOutside = outside, GateAlso = also };
    }

    /// <summary>
    /// One render engine at work of a gate participant, as the Mac's script lists it (ffmpeg from
    /// 5% CPU or ten seconds old, Blender from one full core). Everything that crosses between the two accounts of
    /// the Mac is here: who, since when, ffmpeg or Blender.
    /// </summary>
    internal sealed record GateWorker(string Who, DateTimeOffset Since, string Engine);

    /// <summary>More rows than people could ever share the Mac are not read.</summary>
    internal const int MaxWorkers = 8;

    /// <summary>A person of the gate, as the script prints it: 1 to 32 ASCII letters, digits, '-' or '_'.</summary>
    internal static bool GateName(string name) => name.Length is >= 1 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool SameName(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "worker &lt;Who&gt; &lt;unix start&gt; &lt;ffmpeg|blender&gt;", as strict as the gate's other rows: exactly four fields, the name
    /// of the gate's charset, a start made only of digits that is neither in the future (90 s of the other
    /// clock's drift) nor older than a year, and one of the two engines. Anything else is not a worker.
    /// </summary>
    internal static GateWorker? Worker(string[] parts, DateTimeOffset now)
    {
        if (parts.Length != 4 || parts[0] != "worker" || !GateName(parts[1]) || parts[3] is not ("ffmpeg" or "blender")) return null;
        if (parts[2].Length is < 1 or > 11 || !parts[2].All(char.IsAsciiDigit) || !long.TryParse(parts[2], NumberStyles.None, Inv, out var seconds)) return null;
        var unix = now.ToUnixTimeSeconds();
        return seconds <= 0 || seconds > unix + 90 || seconds < unix - 366L * 86400 ? null : new GateWorker(parts[1], DateTimeOffset.FromUnixTimeSeconds(seconds), parts[3]);
    }

    /// <summary>A worker stays this many readings after the last one that listed it, and never longer than HoldSeconds.</summary>
    internal const int HoldReadings = 2, HoldSeconds = 90;

    /// <summary>
    /// The Mac's script has no memory and ps answers with the CPU of that instant (measured on the
    /// Mac mini: a process that stops reads 0% one second later). An engine that dips under its cut at the moment of
    /// a reading would make the other account's card say "livre" in the middle of a render, while the owner's own card
    /// keeps it (Detect). So a worker stays for HoldReadings readings after the last one that listed it, never past
    /// HoldSeconds (hidden, the readings are a minute apart): about fifteen seconds with the panel open. The memory
    /// travels in Detect's own set, as "worker:Who:engine:start:last listed:readings missed", read back as strictly
    /// as a row of the script. A newer row of the same person and engine replaces the one remembered.
    /// </summary>
    internal static void Hold(List<GateWorker> workers, DateTimeOffset now, HashSet<string> before, HashSet<string> seen)
    {
        var unix = now.ToUnixTimeSeconds();
        var listed = workers.ToList();
        foreach (var w in listed) seen.Add($"worker:{w.Who}:{w.Engine}:{w.Since.ToUnixTimeSeconds()}:{unix}:0");
        foreach (var key in before.Where(k => k.StartsWith("worker:", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var k = key.Split(':');
            if (k.Length != 6 || workers.Count >= MaxWorkers || Worker(["worker", k[1], k[3], k[2]], now) is not { } kept) continue;
            if (!long.TryParse(k[4], NumberStyles.None, Inv, out var last) || !int.TryParse(k[5], NumberStyles.None, Inv, out var missed)) continue;
            if (missed >= HoldReadings || last > unix || unix - last > HoldSeconds) continue;
            if (listed.Any(w => SameName(w.Who, kept.Who) && w.Engine == kept.Engine)) continue;
            workers.Add(kept);
            seen.Add($"worker:{kept.Who}:{kept.Engine}:{k[3]}:{last}:{missed + 1}");
        }
    }

    /// <summary>
    /// Who renders outside the gate, one entry per person (the oldest engine), the oldest person first. The gate's own
    /// <paramref name="owner"/> is not repeated (its ffmpeg is the gate's render). With no owner, First is the one the
    /// card shows as rendering; Also lists the rest. The reader's own render seen only by its own processes (a tool the
    /// script does not list, like headless Chrome) stays on its own card as one more name. Null: nobody.
    /// </summary>
    internal static (GateWorker? First, IReadOnlyList<string> Also)? Outside(string? owner, IReadOnlyList<GateWorker> workers, string? me, HeavyTask? local)
    {
        var people = workers.GroupBy(w => w.Who, StringComparer.OrdinalIgnoreCase).Select(g => g.MinBy(w => w.Since)!)
            .Where(w => !SameName(w.Who, owner)).OrderBy(w => w.Since).ThenBy(w => w.Who, StringComparer.OrdinalIgnoreCase).ToList();
        if (people.Count == 0) return null;
        var first = owner is null ? people[0] : null;
        var also = people.Skip(first is null ? 0 : 1).Select(w => w.Who).ToList();
        if (first is not null && me is not null && !SameName(first.Who, me) && local is { Kind: TaskKind.Render or TaskKind.Export } && !also.Any(a => SameName(a, me)))
            also.Add(me);
        return (first, also);
    }

    /// <summary>
    /// The reader renders (its own processes or its script's report say so), the gate gave the
    /// turn to nobody and the reader is one of the gate's people ("me"): that render is outside the gate, by the
    /// reader's name. Without the "me" row (a Mac without the gate) nothing is named.
    /// </summary>
    internal static bool OwnOutside(string? owner, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? me, HeavyTask? local) =>
        owner is null && me is not null && local is { Kind: TaskKind.Render or TaskKind.Export };

    internal static double? ParseTemp(IReadOnlyList<string>? lines)
    {
        if (lines is null || lines.Count == 0) return null;
        var die = new List<double>();
        var soc = new List<double>();
        foreach (var raw in lines)
        {
            var tab = raw.IndexOf('\t');
            if (tab <= 0) continue;
            var name = raw[..tab].Trim();
            if (!double.TryParse(raw[(tab + 1)..].Trim().Replace(',', '.'), NumberStyles.Float, Inv, out var val)) continue;
            if (val is <= 5 or >= 130) continue;
            if (name.Contains("tcal", StringComparison.OrdinalIgnoreCase) || name.Contains("NAND", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("tdie", StringComparison.OrdinalIgnoreCase)) die.Add(val);
            else if (name.Contains("SOC", StringComparison.OrdinalIgnoreCase) || name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || name.Contains("tdev", StringComparison.OrdinalIgnoreCase))
                soc.Add(val);
        }
        if (die.Count > 0) return die.Average();
        return soc.Count > 0 ? soc.Average() : null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        Poke();
    }
}

/// <summary>The card's four shortcuts. Each one says what went wrong instead of failing in silence.</summary>
internal static class MacActions
{
    /// <summary>The card's controls, in the order they are drawn: two rows of four, the last one a check box.</summary>
    public static readonly string[] Ids = ["tela", "terminal", "arquivos", "processos", "atualizar", "limpar", "otimizar", "login"];
    public static string Label(string id) => id switch
    {
        "tela" => "Tela", "terminal" => "Terminal", "arquivos" => "Arquivos", "processos" => "Processos",
        "atualizar" => "Atualizar", "limpar" => "Limpar", "otimizar" => "Otimizar", "login" => "Login", "t3" => "T3", _ => id
    };
    public static string Tip(string id) => id switch
    {
        "tela" => "Ver e controlar a tela do Mac no RustDesk (a senha é pedida pelo RustDesk e não fica salva)",
        "terminal" => "Abrir um terminal já conectado ao Mac (ssh mac)",
        "arquivos" => $"Abrir a pasta de troca {MacConfig.ExchangeFolder}",
        "processos" => "Ver os processos do Mac, do mais pesado ao mais leve, reduzir prioridade ou encerrar (com confirmação)",
        "atualizar" => "Ler os números do Mac agora",
        "limpar" => "Limpar caches, quadros/segmentos de render (_render_*, quadros) e ver a Lixeira do Mac",
        "otimizar" => "Aliviar processos pesados ociosos (renice +10) e caches rápidos sem interromper renders ou IAs",
        "login" => LoginOn ? "Abrir no login: ligado. O QuotaDesk abre sozinho ao entrar no Windows (clique para desligar)"
            : "Abrir no login: desligado. Clique para o QuotaDesk abrir sozinho ao entrar no Windows",
        "t3" => "Abrir o T3 Code do Mac no navegador",
        _ => ""
    };

    private static bool? _login;
    /// <summary>"Abrir no login": the QuotaDesk itself opening with Windows (the same switch as Settings → Geral).</summary>
    public static bool LoginOn => _login ??= Startup.IsEnabled;
    public static void SetLogin(bool on) { Startup.Set(on); _login = on; }
    /// <summary>Settings may have changed it: read again on the next drawing.</summary>
    public static void ForgetLogin() => _login = null;

    /// <summary>
    /// RustDesk, where its installer puts it;
    /// null = not installed. QuotaDesk never installs it.
    /// </summary>
    public static string? FindRustDesk()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        }.Where(r => r.Length > 0).Distinct();
        foreach (var root in roots)
            if (Path.Combine(root, "RustDesk", "rustdesk.exe") is var path && File.Exists(path)) return path;
        return null;
    }

    public static string NoViewerText => "O RustDesk não foi encontrado neste computador.\n\n" +
        "Para ver a tela do Mac, instale o RustDesk e clique em Tela de novo. O QuotaDesk não instala nada sozinho.\n\n" +
        "Endereço do Mac (Tailscale): " + MacConfig.Host;

    /// <summary>Runs one shortcut. Returns a message for the user when it could not (null = it opened).</summary>
    public static string? Run(string id)
    {
        try
        {
            switch (id)
            {
                case "tela":
                    if (FindRustDesk() is not { } rustdesk) return NoViewerText;
                    // Straight to the Mac's address over Tailscale; RustDesk asks for the password itself (none kept here).
                    // Through the shell with a normal window, whatever way QuotaDesk itself was started (hidden in the tray).
                    Start(new ProcessStartInfo(rustdesk, "--connect " + MacConfig.Host) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal });
                    return null;
                case "terminal":
                    var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
                    if (File.Exists(wt))
                    {
                        var info = new ProcessStartInfo(wt) { UseShellExecute = false };
                        foreach (var a in new[] { "new-tab", "--title", "Mac", MacConfig.SshExe, MacConfig.SshAlias }) info.ArgumentList.Add(a);
                        Start(info);
                    }
                    else
                    {
                        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = true };
                        foreach (var a in new[] { "-NoExit", "-Command", $"& '{MacConfig.SshExe}' {MacConfig.SshAlias}" }) info.ArgumentList.Add(a);
                        Start(info);
                    }
                    return null;
                case "arquivos":
                    if (string.IsNullOrWhiteSpace(MacConfig.ExchangeFolder)) return "Defina QUOTADESK_MAC_EXCHANGE com a pasta compartilhada.";
                    if (!Directory.Exists(MacConfig.ExchangeFolder)) return $"A pasta {MacConfig.ExchangeFolder} não existe mais neste computador.";
                    Start(new ProcessStartInfo("explorer.exe", $"\"{MacConfig.ExchangeFolder}\"") { UseShellExecute = true });
                    return null;
                case "t3":
                    if (MacConfig.T3Url is not { } t3) return "Endereço do T3 do Mac não definido: Configurações → PC → Mac.";
                    Start(new ProcessStartInfo(t3) { UseShellExecute = true });
                    return null;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            ErrorLog.Write("mac-" + id, ex);
            return $"Não foi possível abrir: {ex.Message}";
        }
        return null;
    }

    /// <summary>Checks only: what would start, without starting it.</summary>
    internal static Func<ProcessStartInfo, bool>? StartOverride { get; set; }

    private static void Start(ProcessStartInfo info)
    {
        if (StartOverride is { } fake) { fake(info); return; }
        Process.Start(info)?.Dispose();
    }

    /// <summary>The message box, posted so it never opens inside the click.</summary>
    public static void RunWithNotice(string id, IWin32Window? owner)
    {
        if (Run(id) is not { } problem) return;
        var warning = id == "tela" ? MessageBoxIcon.Information : MessageBoxIcon.Warning;
        MessageBox.Show(owner, problem, "QuotaDesk · " + MacConfig.Name, MessageBoxButtons.OK, warning);
    }
}
