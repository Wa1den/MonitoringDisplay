using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

using MonitoringDisplay.Plugins;
using static MonitoringDisplay.Text.Loc;
using Directory = System.IO.Directory;

namespace MonitoringDisplay;

/// <summary>
/// Finds, loads and runs plugins (<see cref="IPanelPlugin"/>), as in CaseLight.
///
/// A plugin is a DLL in one of <see cref="Roots"/>, or a folder there with the DLL and what it
/// needs. Nothing of it is loaded until it is switched on: loading a DLL runs its code. Once
/// loaded it stays loaded until the program exits; switching it off disposes the plugin.
///
/// Everything here runs on the UI thread. A plugin's properties may throw at any time, so each
/// is read through <see cref="Safe{T}"/>: the error is shown beside the plugin, the panel goes on.
/// </summary>
public sealed class PluginHost : IDisposable
{
    /// <summary>The plugins folder next to the settings: always writable, stays when the program is replaced.</summary>
    public static string UserRoot => Path.Combine(Config.Folder, "plugins");

    /// <summary>The plugins folder next to the program.</summary>
    public static string AppRoot => Path.Combine(AppContext.BaseDirectory, "plugins");

    /// <summary>Where plugins are looked for; of two with one name the first is taken.</summary>
    static string[] Roots => [UserRoot, AppRoot];

    static readonly string Contract = typeof(IPanelPlugin).Assembly.GetName().Name!;

    /// <summary>A plugin file or folder, and what became of it.</summary>
    public sealed class Entry
    {
        /// <summary>Name of the folder or of the DLL without its extension: what the settings store.</summary>
        public required string Id { get; init; }
        public required string Path { get; init; }
        public List<IPanelPlugin> Plugins { get; } = new();

        /// <summary>Why it did not load or what broke since; empty if nothing did.</summary>
        public string Error { get; internal set; } = "";

        public bool Running => Plugins.Count > 0;
        internal List<Type>? Types;
        internal bool Tried;
        internal readonly HashSet<string> Logged = new();

        internal string[] Dlls => File.Exists(Path) ? [Path] : Directory.Exists(Path) ? Directory.GetFiles(Path, "*.dll") : [];

        /// <summary>Version from the properties of the DLL, which runs none of its code; empty if it has none.</summary>
        public string Version
        {
            get
            {
                try
                {
                    var dll = Dlls.FirstOrDefault(IsPlugin);
                    // сборка дописывает к версии хэш коммита после «+»
                    return dll == null ? "" : System.Diagnostics.FileVersionInfo.GetVersionInfo(dll).ProductVersion?.Split('+')[0] ?? "";
                }
                catch { return ""; }
            }
        }
    }

    /// <summary>A running widget with its id on the panel, "plugin/widget".</summary>
    public sealed record Widget(string Id, Entry Entry, IPanelWidget Source);

    /// <summary>A device of a running plugin with its id in the settings, "plugin/device".</summary>
    public sealed record Device(string Id, string Name, string Kind, Charge? Charge);

    /// <summary>A condition of a running plugin with its id in the settings, "plugin/condition".</summary>
    sealed record Condition(string Id, Entry Entry, IPanelCondition Source);

    readonly List<Entry> _entries = new();
    List<Condition> _conditions = new();

    /// <summary>Whether a plugin's condition holds now; false while the plugin is off or fails.</summary>
    public bool Holds(string id) => _conditions.Find(c => c.Id == id) is { } c && Safe(c.Entry, () => c.Source.Holds, false);

    public IReadOnlyList<Entry> Entries => _entries;

    /// <summary>The widgets of the running plugins, as last registered.</summary>
    public IReadOnlyList<Widget> Widgets { get; private set; } = [];

    /// <summary>Looks through the folders again; true when the set of plugins changed.</summary>
    public bool Scan()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in Roots)
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var folder in Directory.GetDirectories(root))
                    if (Directory.GetFiles(folder, "*.dll").Any(IsPlugin)) found.TryAdd(Path.GetFileName(folder), folder);
                foreach (var dll in Directory.GetFiles(root, "*.dll"))
                    if (IsPlugin(dll)) found.TryAdd(Path.GetFileNameWithoutExtension(dll), dll);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        var gone = _entries.Where(e => !found.Values.Contains(e.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var e in gone)
        {
            Stop(e);
            _entries.Remove(e);
        }
        var fresh = found.Where(f => _entries.All(e => !string.Equals(e.Path, f.Value, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var (id, path) in fresh) _entries.Add(new Entry { Id = id, Path = path });
        _entries.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        return gone.Count + fresh.Count > 0;
    }

    static readonly Dictionary<(string, DateTime), bool> Checked = new();

    /// <summary>
    /// Whether a DLL is built against the contract, by its metadata and without loading it: a
    /// library lying beside a plugin is not offered as one.
    /// </summary>
    static bool IsPlugin(string dll)
    {
        if (string.Equals(Path.GetFileNameWithoutExtension(dll), Contract, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var key = (dll, File.GetLastWriteTimeUtc(dll));
            if (Checked.TryGetValue(key, out bool known)) return known;
            using var pe = new PEReader(File.OpenRead(dll));
            bool yes = false;
            if (pe.HasMetadata)
            {
                var md = pe.GetMetadataReader();
                yes = md.AssemblyReferences.Any(r => md.GetString(md.GetAssemblyReference(r).Name) == Contract);
            }
            return Checked[key] = yes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) { return false; }
    }

    /// <summary>Starts the plugins named and stops the rest, then hands their widgets and grids to <see cref="Layouts"/>.</summary>
    public void Apply(IReadOnlyCollection<string> enabled, IReadOnlyDictionary<string, bool> options)
    {
        SetOptions(options);
        foreach (var e in _entries)
        {
            bool want = enabled.Contains(e.Id, StringComparer.OrdinalIgnoreCase);
            if (!want)
            {
                Stop(e);
                e.Tried = false;
                e.Error = "";
            }
            else if (!e.Running && !e.Tried) Start(e);
        }
        Register();
    }

    static readonly Regex Name = new("^[A-Za-z0-9-]{1,60}$");

    void Start(Entry e)
    {
        e.Tried = true;
        e.Error = "";
        try { e.Types ??= FindTypes(e); }
        catch (Exception ex) { Fail(e, ex); return; }
        if (e.Types.Count == 0) { e.Error = T("plugins.error.empty"); return; }

        foreach (var type in e.Types)
        {
            IPanelPlugin? plugin = null;
            try
            {
                plugin = (IPanelPlugin)Activator.CreateInstance(type)!;
                if (plugin.ApiVersion != PluginApi.Version) throw new InvalidOperationException(T("plugins.error.version", plugin.ApiVersion, PluginApi.Version));
                string id = plugin.Id;
                if (!Name.IsMatch(id)) throw new InvalidOperationException(T("plugins.error.id", id));
                if (_entries.SelectMany(x => x.Plugins).Any(p => p.Id == id)) throw new InvalidOperationException(T("plugins.error.twice", id));

                string data = Path.Combine(Config.Folder, "plugin-data", id);
                Directory.CreateDirectory(data);
                plugin.Start(new Context(this, plugin, id, data));
                e.Plugins.Add(plugin);
                Log.Write("плагины", $"запущен {id}, {e.Path}");
            }
            catch (Exception ex)
            {
                Fail(e, ex);
                try { plugin?.Dispose(); } catch { }
            }
        }
    }

    /// <summary>The city of the weather, for the plugins; set by <see cref="Host"/>, read on their threads.</summary>
    public PluginPlace? Place { get => _place; set => _place = value; }
    volatile PluginPlace? _place;

    /// <summary>Options that differ from their defaults, "plugin/option"; a copy, since plugins read it on their threads.</summary>
    volatile IReadOnlyDictionary<string, bool> _options = new Dictionary<string, bool>();

    /// <summary>Hands the edited options to the plugins.</summary>
    public void SetOptions(IReadOnlyDictionary<string, bool> options) => _options = new Dictionary<string, bool>(options);

    sealed record Context(PluginHost Host, IPanelPlugin Plugin, string Id, string DataFolder) : IPluginContext
    {
        public bool Option(string id) =>
            Host._options.TryGetValue(Id + "/" + id, out bool on) ? on : Plugin.Options.FirstOrDefault(o => o.Id == id)?.Default == true;

        public string Language => Text.Loc.Language;
        public PluginPlace? Place => Host.Place;
        public void Log(string text) => MonitoringDisplay.Log.Write("плагин " + Id, text);
    }

    static void Stop(Entry e)
    {
        foreach (var p in e.Plugins)
            try { p.Dispose(); } catch (Exception ex) { Log.Write("плагины", e.Id + ": " + ex.Message); }
        e.Plugins.Clear();
    }

    /// <summary>Shows an error beside the plugin; each goes to the journal once a run, as it may repeat every second.</summary>
    static void Fail(Entry e, Exception ex)
    {
        e.Error = ex.Message;
        if (e.Logged.Count < 20 && e.Logged.Add(ex.Message)) Log.Write("плагины", e.Id + ": " + ex);
    }

    /// <summary>The page could not run a widget's script.</summary>
    public void PageError(string widget, string message)
    {
        if (Widgets.FirstOrDefault(w => w.Id == widget) is { } w) Fail(w.Entry, new InvalidOperationException(w.Source.Id + ": " + message));
    }

    public static T Safe<T>(Entry e, Func<T> read, T otherwise)
    {
        try { return read(); }
        catch (Exception ex) { Fail(e, ex); return otherwise; }
    }

    /// <summary>Hands the widgets and grids of the running plugins to the layout; again after a change of the language, for their titles.</summary>
    public void Register()
    {
        var widgets = new List<Widget>();
        var infos = new List<WidgetInfo>();
        var grids = new List<(string, PluginGrid)>();
        var conditions = new List<Condition>();
        var conditionInfos = new List<ConditionInfo>();
        foreach (var e in _entries)
        foreach (var p in e.Plugins)
        {
            foreach (var w in Safe(e, () => p.Widgets.ToList(), []))
                Safe(e, () =>
                {
                    if (!Name.IsMatch(w.Id)) throw new InvalidOperationException(T("plugins.error.id", w.Id));
                    string id = p.Id + "/" + w.Id;
                    if (widgets.Any(x => x.Id == id)) throw new InvalidOperationException(T("plugins.error.twice", id));
                    var fits = w.Sizes.Distinct().Select(Kind).ToArray();
                    if (fits.Length == 0) throw new InvalidOperationException(T("plugins.error.sizes", w.Id));
                    string? condition = w.Condition;
                    infos.Add(new WidgetInfo(id, fits, condition != null) { PluginTitle = w.Title, PluginCondition = condition, PluginColor = w.Color });
                    widgets.Add(new Widget(id, e, w));
                    return true;
                }, false);
            foreach (var g in Safe(e, () => p.Grids.ToList(), []))
                Safe(e, () =>
                {
                    if (!Name.IsMatch(g.Id)) throw new InvalidOperationException(T("plugins.error.id", g.Id));
                    Layouts.CheckGrid(g);
                    grids.Add((p.Id + "/" + g.Id, g));
                    return true;
                }, false);
            foreach (var c in Safe(e, () => p.Conditions.ToList(), []))
                Safe(e, () =>
                {
                    if (!Name.IsMatch(c.Id)) throw new InvalidOperationException(T("plugins.error.id", c.Id));
                    string id = p.Id + "/" + c.Id;
                    if (conditions.Any(x => x.Id == id)) throw new InvalidOperationException(T("plugins.error.twice", id));
                    conditionInfos.Add(new ConditionInfo(id, c.Title is { Length: > 0 } title ? title : c.Id, c.Note));
                    conditions.Add(new Condition(id, e, c));
                    return true;
                }, false);
        }
        Widgets = widgets;
        _conditions = conditions;
        Layouts.SetPlugins(infos, grids, conditionInfos);
    }

    public static SlotKind Kind(PlaceSize size) => size switch { PlaceSize.ExtraLarge => SlotKind.Full, PlaceSize.Large => SlotKind.Wide, _ => SlotKind.Small };

    /// <summary>What the page needs to build the cards of plugin widgets.</summary>
    public Dictionary<string, object> ForPage() => Widgets.ToDictionary(w => w.Id, w => Safe<object>(w.Entry, () => new
    {
        html = w.Source.Sizes.Distinct().ToDictionary(s => Kind(s) switch { SlotKind.Full => "F", SlotKind.Wide => "W", _ => "S" }, s => w.Source.Html(s)),
        css = w.Source.Css,
        script = w.Source.Script
    }, new { html = new Dictionary<string, string>(), css = "", script = "" }));

    /// <summary>The devices of the running plugins with their charge now.</summary>
    public List<Device> Devices()
    {
        var list = new List<Device>();
        foreach (var e in _entries)
        foreach (var p in e.Plugins)
            foreach (var d in Safe(e, () => p.Devices.ToList(), []))
                if (Safe<Device?>(e, () => new Device(p.Id + "/" + d.Id, d.Name, d.Kind switch
                    {
                        ChargeKind.Headset => "headset", ChargeKind.Mouse => "mouse", ChargeKind.Keyboard => "keyboard",
                        ChargeKind.Gamepad => "gamepad", ChargeKind.Laptop => "laptop", _ => "device"
                    }, d.Charge is { } c ? c with { Percent = Math.Clamp(c.Percent, 0, 100) } : null), null) is { } device)
                    list.Add(device);
        return list;
    }

    /// <summary>
    /// The plugin classes of an entry. Every entry has a load context of its own, so two plugins
    /// can carry different versions of one library. The contract assembly is the program's own
    /// copy: with another one the plugin's classes would implement an interface the program does
    /// not know.
    /// </summary>
    static List<Type> FindTypes(Entry e)
    {
        var context = new PluginContext(File.Exists(e.Path) ? Path.GetDirectoryName(e.Path)! : e.Path);
        var types = new List<Type>();
        foreach (var dll in e.Dlls.Where(IsPlugin))
            types.AddRange(context.LoadShared(dll).GetExportedTypes().Where(t => t is { IsClass: true, IsAbstract: false }
                && typeof(IPanelPlugin).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null));
        return types;
    }

    sealed class PluginContext(string folder) : AssemblyLoadContext(Path.GetFileName(folder))
    {
        /// <summary>
        /// Libraries already loaded by some plugin, by full name: the same version is shared.
        /// Two copies of NAudio crashed CaseLight, since one COM object has one wrapper, typed by
        /// the copy that asked first.
        /// </summary>
        static readonly Dictionary<string, Assembly> Shared = new(StringComparer.OrdinalIgnoreCase);

        protected override Assembly? Load(AssemblyName name)
        {
            // null отдаёт поиск основному контексту: там контракт и сама платформа
            if (name.Name == Contract) return null;
            string path = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(path) ? LoadShared(path) : null;
        }

        public Assembly LoadShared(string path)
        {
            string fullName = AssemblyName.GetAssemblyName(path).FullName;
            return Shared.TryGetValue(fullName, out var loaded) ? loaded : Shared[fullName] = LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string name)
        {
            string path = Path.Combine(folder, name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll");
            return File.Exists(path) ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        }
    }

    // ---- переход с 0.15 ----

    const string SharedCharge = "MonitoringDisplay.SharedCharge";

    /// <summary>
    /// Before 0.16.0 the program itself read the charge from HeadsetSwitch and MouseKeep. Where
    /// that was on, the plugin now doing it is unpacked from the exe and switched on, so an
    /// update changes nothing on the panel. The old fields go from the file on the next Apply.
    /// </summary>
    public static void Migrate(Config c)
    {
        bool headset = c.BatteryHeadset == true, mouse = c.BatteryMouse == true;
        c.BatteryHeadset = c.BatteryMouse = null;
        if (!headset && !mouse) return;
        try
        {
            if (!File.Exists(Path.Combine(UserRoot, SharedCharge + ".dll")))
            {
                using var dll = typeof(PluginHost).Assembly.GetManifestResourceStream("plugins/" + SharedCharge + ".dll")
                                ?? throw new InvalidOperationException("в программе нет " + SharedCharge);
                Directory.CreateDirectory(UserRoot);
                using var file = File.Create(Path.Combine(UserRoot, SharedCharge + ".dll"));
                dll.CopyTo(file);
            }
        }
        catch (Exception ex)
        {
            Log.Write("плагины", "перенос заряда в плагин: " + ex.Message);
            return;
        }
        if (!c.Plugins.Contains(SharedCharge)) c.Plugins.Add(SharedCharge);
        if (!headset) c.HiddenBatteries.Add("shared-charge/headset");
        if (!mouse) c.HiddenBatteries.Add("shared-charge/mouse");
    }

    public void Dispose()
    {
        foreach (var e in _entries) Stop(e);
    }
}
