using System.Drawing.Drawing2D;
using System.Reflection;
using Microsoft.Win32;

namespace StykkerDisplay;

// Das Tray-Symbol. Ein Klick öffnet das Menü mit allen Monitoren; ein Haken heißt "an".
public sealed class TrayApp : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 1500 };
    private HashSet<string> _available = [];
    private DateTime _ownChangeUntil = DateTime.MinValue;
    private DateTime _enforceUntil;
    private readonly EventWaitHandle _quit;
    private readonly PowerEvents? _power;

    public TrayApp()
    {
        // Die Zentrale übernimmt Display als Modul: dann beendet sich die App (Instance.TakeOver).
        var ui = SynchronizationContext.Current;
        _quit = Instance.ListenForQuit(() =>
        {
            Log.Write("the hub takes over: closing");
            if (ui != null) ui.Post(_ => ExitThread(), null); else Application.Exit();
        });

        _menu.Opening += (_, _) => BuildMenu();
        _icon = new NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "Stykker Display",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            // Dasselbe Menü auch mit links; NotifyIcon kann das nur über die interne Methode.
            typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(_icon, null);
        };

        _debounce.Tick += (_, _) => { _debounce.Stop(); OnDisplaysChanged(); };
        SystemEvents.DisplaySettingsChanged += OnSystemDisplayEvent;
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Resume) { _enforceUntil = DateTime.Now.AddSeconds(30); _debounce.Start(); }
        };
        // Bei Modern Standby gibt es kein Resume, aber der Bildschirm geht wieder an: genauso durchsetzen.
        try
        {
            _power = new PowerEvents(() => ui?.Post(_ =>
            {
                _enforceUntil = DateTime.Now.AddSeconds(30);
                _debounce.Stop();
                _debounce.Start();
            }, null), Log.Write);
        }
        catch (Exception ex) { Log.Write($"power events: {ex.Message}"); }

        // Nach der Anmeldung stellt Windows die Anordnung manchmal verspätet her; darum eine Weile durchsetzen.
        _enforceUntil = DateTime.Now.AddSeconds(30);
        Enforce(null);
        _available = Current().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var again = new System.Windows.Forms.Timer { Interval = 8000 };
        again.Tick += (_, _) => { again.Stop(); again.Dispose(); Enforce(null); };
        again.Start();
    }

    private void OnSystemDisplayEvent(object? sender, EventArgs e)
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private static List<Monitor> Current()
    {
        try { return Displays.List(); }
        catch (Exception ex) { Log.Write($"list: {ex.Message}"); return []; }
    }

    private void Enforce(ISet<string>? only)
    {
        _ownChangeUntil = DateTime.Now.AddSeconds(4);
        Controller.ApplySaved(only);
    }

    private void OnDisplaysChanged()
    {
        var now = Current();
        var nowIds = now.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (DateTime.Now < _enforceUntil)
        {
            Enforce(null);
        }
        else
        {
            // Neu aufgetaucht (TV eingeschaltet): Windows schaltet ihn oft selbst dazu – gemerkten Zustand herstellen.
            var appeared = nowIds.Where(id => !_available.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (appeared.Count > 0)
                Enforce(appeared);

            // Schon da gewesen und anders geschaltet, ohne uns: der Benutzer hat es in Windows geändert.
            if (DateTime.Now > _ownChangeUntil)
                Controller.AdoptActual(Current().Where(m => _available.Contains(m.Id)));
        }
        _available = nowIds;
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        var monitors = Current();
        if (monitors.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("No displays found") { Enabled = false });

        var activeCount = monitors.Count(m => m.Active);
        foreach (var m in monitors)
        {
            var item = new ToolStripMenuItem(m.Name)
            {
                Checked = m.Active,
                // Den letzten aktiven Monitor nicht abschalten lassen.
                Enabled = !(m.Active && activeCount <= 1),
                ToolTipText = m.Active ? "On – click to turn off" : "Off – click to turn on",
            };
            var target = m;
            item.Click += (_, _) => Switch(target, !target.Active);
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new ToolStripSeparator());
        var auto = new ToolStripMenuItem("Start with Windows") { Checked = Autostart.IsEnabled() };
        auto.Click += (_, _) =>
        {
            try { Autostart.Set(!auto.Checked); }
            catch (Exception ex) { ShowError(ex); }
        };
        _menu.Items.Add(auto);
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += (_, _) => ExitThread();
        _menu.Items.Add(exit);
    }

    private void Switch(Monitor m, bool on)
    {
        try
        {
            _ownChangeUntil = DateTime.Now.AddSeconds(4);
            Controller.Set(m, on);
        }
        catch (Exception ex)
        {
            Log.Write($"switch {m.Name}: {ex.Message}");
            ShowError(ex);
        }
    }

    private void ShowError(Exception ex) =>
        _icon.ShowBalloonTip(5000, "Stykker Display", ex.Message, ToolTipIcon.Error);

    protected override void ExitThreadCore()
    {
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplayEvent;
        _quit.Dispose();
        _power?.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }

    // Ein kleiner Bildschirm, gezeichnet statt als Datei.
    private static Icon MakeIcon()
    {
        var size = SystemInformation.SmallIconSize.Width;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = size / 16f;
            using var frame = new SolidBrush(Color.FromArgb(230, 230, 230));
            using var screen = new SolidBrush(Color.FromArgb(70, 140, 230));
            g.FillRectangle(frame, 1 * u, 2 * u, 14 * u, 9.5f * u);
            g.FillRectangle(screen, 2 * u, 3 * u, 12 * u, 7.5f * u);
            g.FillRectangle(frame, 7 * u, 11.5f * u, 2 * u, 2 * u);
            g.FillRectangle(frame, 4 * u, 13.5f * u, 8 * u, 1.5f * u);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
