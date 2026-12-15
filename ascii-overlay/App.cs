using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

sealed class App : ApplicationContext {
  sealed class HotKeys : NativeWindow {
    public Action<int> Hit; public HotKeys() => CreateHandle(new CreateParams());
    protected override void WndProc(ref Message m) { if (m.Msg == 0x312) Hit?.Invoke((int)m.WParam); base.WndProc(ref m); }
  }
  static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
  readonly HotKeys keys = new(); readonly NotifyIcon tray; readonly PanelForm panel; readonly Toast toast = new(); readonly System.Windows.Forms.Timer tick = new() { Interval = 500 }; readonly ToolStripMenuItem toggleItem; readonly ShareForm share;
  OverlayForm overlay; Live live; Settings settings = new(); Rectangle? area; bool picking; long lastFrames, lastContent, lastAt;
  public bool NoClipboard; public Action<JsonElement> Spy; public PanelForm Panel => panel; public Live Current => live; public OverlayForm Overlay => overlay;

  public App() {
    var ic = MakeIcon(); panel = new PanelForm(ic); share = new ShareForm(ic) { Closed1 = () => { if (live != null) live.Share = 0; State(); } };
    var m = new ContextMenuStrip(); toggleItem = new ToolStripMenuItem("Turn on live ASCII", null, (_, _) => Toggle()) { ShortcutKeyDisplayString = "Ctrl+Shift+F9" }; m.Items.Add(toggleItem);
    m.Items.Add(new ToolStripMenuItem("Snip to chat art", null, (_, _) => Snip()) { ShortcutKeyDisplayString = "Ctrl+Shift+F10" });
    m.Items.Add(new ToolStripMenuItem("Take an ASCII screenshot", null, (_, _) => Screenshot()) { ShortcutKeyDisplayString = "Ctrl+Shift+F12" });
    m.Items.Add(new ToolStripMenuItem("Window for screen sharing", null, (_, _) => Share()) { ShortcutKeyDisplayString = "Ctrl+Shift+F7" });
    m.Items.Add(new ToolStripMenuItem("Freeze or unfreeze", null, (_, _) => Freeze()) { ShortcutKeyDisplayString = "Ctrl+Shift+F8" });
    m.Items.Add(new ToolStripMenuItem("Controls", null, (_, _) => ShowPanel(true)) { ShortcutKeyDisplayString = "Ctrl+Shift+F11" });
    m.Items.Add(new ToolStripSeparator()); m.Items.Add("Quit", null, (_, _) => Quit());
    tray = new NotifyIcon { Icon = ic, Text = "ASCII overlay", Visible = true, ContextMenuStrip = m }; tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowPanel(true); };
    keys.Hit = id => { if (id == 0) Freeze(); else if (id == 1) Toggle(); else if (id == 2) Snip(); else if (id == 3) ShowPanel(!panel.Visible); else if (id == 4) Screenshot(); else Share(); };
    var taken = new List<string>(); for (int i = 0; i <= 5; i++) if (!Win.RegisterHotKey(keys.Handle, i, 0x2 | 0x4 | 0x4000, (uint)(i == 5 ? 0x76 : 0x77 + i))) taken.Add("F" + (i == 5 ? 7 : 8 + i));
    tick.Tick += (_, _) => Tick(); tick.Start();
    panel.Show(); panel.Place(); Win.Top(panel);
    _ = Begin(taken);
  }
  async Task Begin(List<string> taken) {
    try { await panel.Start(Got); } catch (Exception e) { MessageBox.Show("The control panel could not open: " + e.Message, "ASCII overlay"); return; }
    if (taken.Count > 0) toast.Say("Another app is using Ctrl+Shift+" + string.Join(", ", taken) + ". Use the tray icon instead.");
  }
  void Got(JsonElement e) {
    switch (e.GetProperty("t").GetString()) {
      case "ready": panel.Ready = true; State(); break;
      case "settings": var s = e.GetProperty("s").Deserialize<Settings>(Web); SetSettings(s.Fit()); break;
      case "toggle": Toggle(); break;
      case "snip": Snip(); break;
      case "area": PickArea(); break;
      case "whole": SetArea(null); break;
      case "shot": Screenshot(); break;
      case "freeze": Freeze(); break;
      case "share": Share(); break;
      case "folder": Directory.CreateDirectory(Folder); Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true }); break;
      case "render": RenderPicture(e.GetProperty("img").GetString()); break;
      case "copy": Copy(e.GetProperty("text").GetString(), e.GetProperty("label").GetString()); break;
    }
    Spy?.Invoke(e);
  }
  void Copy(string text, string label) {
    if (NoClipboard) return; // developer checks must not touch the real clipboard
    try { Clipboard.SetDataObject(text, true, 8, 40); toast.Say(label); }
    catch (ExternalException) { toast.Say("Another app is holding the clipboard. Press Copy again in the controls."); }
  }
  void State() {
    var on = overlay?.Bounds ?? area ?? Screen.FromControl(panel).Bounds;
    panel.Send(new { t = "state", on = live != null, frozen = live is { Frozen: true }, sharing = share.Visible, area = area != null, w = on.Width, h = on.Height });
    toggleItem.Text = live != null ? "Turn off live ASCII" : "Turn on live ASCII";
  }
  public void SetArea(Rectangle? r) { area = r; if (live != null) { Off(); On(); } State(); }
  public void SetSettings(Settings s) {
    bool rebuild = live != null && s.Instant != settings.Instant; settings = s; // this choice is fixed when the overlay starts
    if (rebuild) { Off(); On(); State(); } else live?.Set(s);
  }
  public void Toggle() { if (live != null) Off(); else On(); State(); }
  void On() {
    var r = area ?? Screen.FromPoint(Cursor.Position).Bounds; overlay = new OverlayForm(r); overlay.Show(); overlay.Bounds = r;
    live = new Live(overlay.Handle, r, settings, msg => OnUi(() => { Off(); State(); toast.Say("Live ASCII stopped. " + msg); }));
    if (share.Visible) { if (share.Shape != r.Size) share.Fit(r.Size); live.Share = share.Handle; }
    lastFrames = lastContent = 0; lastAt = Stopwatch.GetTimestamp(); Raise();
  }
  /// Opens or closes the window that Discord, Zoom, Teams or OBS can share. Turns live ASCII on if needed.
  public void Share() {
    if (share.Visible) { share.Hide(); if (live != null) live.Share = 0; State(); return; }
    if (live == null) On();
    if (share.Shape != overlay.Bounds.Size) share.Fit(overlay.Bounds.Size); // keeps your size and place after the first time
    share.Show(); live.Share = share.Handle; Win.Top(overlay);
    toast.Say("In Discord or Zoom, share the window called \"ASCII overlay - share this window\". It can sit behind other windows."); State();
  }
  /// Holds one frame and lets screen capture see it, so the Snipping Tool works. Again to carry on.
  public void Freeze() {
    if (live is { Frozen: true }) { Thaw(); State(); return; }
    if (live == null) On();
    var mine = live; mine.Freeze(() => OnUi(() => {
      if (live != mine || !mine.Frozen) return; // already carried on
      Win.ShowToCapture(overlay); toast.Say("Frozen. Win+Shift+S to snip it, Ctrl+Shift+F8 to carry on."); State();
    }));
    State();
  }
  void Thaw() { if (live is { Frozen: true }) { Win.HideFromCapture(overlay); live.Thaw(); } }
  /// Background threads report here; harmless if the app is already closing.
  void OnUi(Action act) { try { if (!panel.IsDisposed) panel.BeginInvoke(act); } catch (InvalidOperationException) { } }
  void Off() { live?.Stop(); live = null; overlay?.Dispose(); overlay = null; }
  void Raise() { Win.Top(overlay); Win.Top(panel); Win.Top(toast); }
  void Tick() {
    if (live == null || live.Frozen) return; // while frozen, stay underneath the Snipping Tool
    if (!picking) Raise(); // stay above windows that opened since
    var s = live.Stats; long now = Stopwatch.GetTimestamp(); double sec = (now - lastAt) / (double)Stopwatch.Frequency;
    if (panel.Visible) panel.Send(new { t = "stats", fps = Math.Round((s.frames - lastFrames) / sec), content = Math.Round((live.Content - lastContent) / sec), lag = Math.Max(0, Math.Round(live.ShowMs, 1)) });
    lastFrames = s.frames; lastContent = live.Content; lastAt = now;
  }
  PickForm Pick(string hint) {
    if (picking) return null;
    if (live is { Frozen: true }) { Thaw(); State(); Thread.Sleep(80); } // pick from the real screen, not the characters
    picking = true; bool vis = panel.Visible; if (vis) panel.Hide();
    try { var f = new PickForm(Screen.FromPoint(Cursor.Position), hint); if (f.ShowDialog() == DialogResult.OK) return f; f.Dispose(); return null; }
    finally { if (vis) panel.Show(); picking = false; Raise(); }
  }
  public void Snip() {
    if (!panel.Ready) return;
    using var f = Pick("Drag around what you want as chat art. Esc cancels."); if (f == null) return;
    using var c = f.Crop(); SendSnip(c);
  }
  public void SendSnip(Bitmap c) { using var ms = new MemoryStream(); c.Save(ms, ImageFormat.Png); panel.Send(new { t = "snip", img = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()) }); }
  void PickArea() {
    using var f = Pick("Drag the area to turn into live ASCII. Esc cancels."); if (f == null) return;
    area = new Rectangle(f.Bounds.X + f.Picked.X, f.Bounds.Y + f.Picked.Y, f.Picked.Width, f.Picked.Height); Off(); On(); State();
  }
  public string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ASCII overlay");
  /// Exactly what the live overlay shows. With live off, the screen is converted once in the chosen look.
  public void Screenshot() {
    if (live != null) { live.Grab(b => Keep(b, "Screenshot")); return; }
    var r = area ?? Screen.FromPoint(Cursor.Position).Bounds; var shot = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
    Convert1(shot, "Screenshot");
  }
  void RenderPicture(string url) {
    try { using var ms = new MemoryStream(Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])); using var b = new Bitmap(ms); Convert1(new Bitmap(b), "Picture"); }
    catch (Exception e) { toast.Say("Could not convert that picture. " + e.Message); }
  }
  void Convert1(Bitmap b, string what) {
    var s = settings with { Lens = 0, See = 0 };
    Task.Run(() => { try { using (b) Keep(Pipeline.Still(b, s), what); } catch (Exception e) { OnUi(() => toast.Say("Could not convert that. " + e.Message)); } });
  }
  /// Saves and copies a finished picture. Called from background threads.
  void Keep(Bitmap b, string what) {
    string failed = null;
    try { Directory.CreateDirectory(Folder); b.Save(Path.Combine(Folder, $"ascii-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}.png")); } catch (Exception e) { failed = e.Message; }
    OnUi(() => {
      bool copied = NoClipboard; using (b) if (!NoClipboard) try { Clipboard.SetDataObject(b, true, 8, 40); copied = true; } catch (ExternalException) { }
      toast.Say(failed != null ? $"{what} {(copied ? "copied, but not saved" : "not saved")}. {failed}" : copied ? $"{what} copied, and saved in Pictures" : $"{what} saved in Pictures. Another app is holding the clipboard.");
    });
  }
  public void ShowPanel(bool on) { if (on) { panel.Show(); panel.Activate(); Win.Top(panel); State(); } else panel.Hide(); }
  public void Quit() { tick.Stop(); Off(); share.Dispose(); tray.Visible = false; for (int i = 0; i <= 5; i++) Win.UnregisterHotKey(keys.Handle, i); panel.Quitting = true; panel.Close(); ExitThread(); }
  static Icon MakeIcon() {
    using var b = new Bitmap(32, 32); using var g = Graphics.FromImage(b); g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.FromArgb(247, 229, 139));
    using var f = new Font("Consolas", 25, FontStyle.Bold, GraphicsUnit.Pixel); using var br = new SolidBrush(Color.FromArgb(29, 42, 120)); using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    g.DrawString("@", f, br, new RectangleF(0, -2, 32, 34), sf); return Icon.FromHandle(b.GetHicon());
  }
}

static class Program {
  [STAThread] static void Main(string[] args) {
    ApplicationConfiguration.Initialize();
    if (args.Length > 1 && args[0] == "--still") { Test.Still(args[1], args[2]); return; }
    if (args.Length > 1 && args[0] == "--looks") { Test.Looks(args[1]); return; }
    if (args.Length > 1 && args[0] == "--quit") { Test.QuitSoon(args[1]); return; }
    if (args.Length > 1 && args[0] == "--load") { Test.Load(args[1], args.Length > 2 ? int.Parse(args[2]) : 2000); return; }
    if (args.Length > 1 && args[0] == "--test") { Test.Run(args[1]); return; }
    if (args.Length > 1 && args[0] == "--share") { Test.ShareCheck(args[1]); return; }
    if (args.Length > 1 && args[0] == "--methods") { Test.Methods(args[1]); return; }
    using var one = new EventWaitHandle(false, EventResetMode.AutoReset, "AsciiOverlay.Show", out bool first);
    if (!first) { one.Set(); return; } // already running: bring its controls forward
    var app = new App(); var ui = new WindowsFormsSynchronizationContext();
    ThreadPool.RegisterWaitForSingleObject(one, (_, _) => { try { ui.Post(_ => app.ShowPanel(true), null); } catch (InvalidOperationException) { } }, null, -1, false);
    Application.Run(app);
  }
}

/// Developer checks: "--still in.png outFolder" renders every style; "--test outFolder" measures live speed.
static class Test {
  [DllImport("user32.dll")] static extern void keybd_event(byte k, byte scan, uint flags, nuint extra);
  public static bool Snipper = Environment.GetEnvironmentVariable("ASCII_TEST_SNIPPING_TOOL") == "1";
  public static void Still(string input, string dir) {
    using var b = new Bitmap(input);
    foreach (var (n, s) in new[] { ("a", new Settings { Size = 4 }), ("b", new Settings { Style = 1, Size = 4 }), ("c", new Settings { Style = 1, Size = 6 }), ("d", new Settings { Style = 2, Size = 6, Colour = 2 }), ("e", new Settings { Size = 2, Colour = 3 }), ("f", new Settings { Style = 1, Size = 8, Clarity = .5f, Lens = 90 }) }) {
      using var o = Pipeline.Still(b, s.Fit()); o.Save(Path.Combine(dir, n + ".png"));
    }
  }
  /// "--looks uiFolder": redraw the preview pictures in the panel from looks.js, using the real renderer.
  public static void Looks(string ui) {
    var js = File.ReadAllText(Path.Combine(ui, "looks.js")); Directory.CreateDirectory(Path.Combine(ui, "looks"));
    using var b = new Bitmap(248, 160); using (var g = Graphics.FromImage(b)) {
      g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; var r = new Rectangle(0, 0, 248, 160);
      using (var sky = new LinearGradientBrush(r, Color.FromArgb(30, 60, 130), Color.FromArgb(255, 140, 90), 75f)) g.FillRectangle(sky, r);
      g.FillEllipse(Brushes.Gold, 150, 16, 58, 58); using var far = new SolidBrush(Color.FromArgb(70, 60, 120)); g.FillPolygon(far, new Point[] { new(0, 130), new(60, 66), new(112, 116), new(170, 74), new(248, 132), new(248, 160), new(0, 160) });
      using var near = new SolidBrush(Color.FromArgb(28, 28, 60)); g.FillPolygon(near, new Point[] { new(0, 142), new(90, 112), new(180, 146), new(248, 120), new(248, 160), new(0, 160) });
      using var f = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel); g.DrawString("Hello 123", f, Brushes.White, 10, 10);
    }
    foreach (var l in JsonDocument.Parse(js[js.IndexOf('[')..]).RootElement.EnumerateArray()) {
      using var o = Pipeline.Still(b, l.Deserialize<Settings>(new JsonSerializerOptions(JsonSerializerDefaults.Web)).Fit()); o.Save(Path.Combine(ui, "looks", l.GetProperty("id").GetString() + ".png"));
    }
  }
  sealed class Mover : Form {
    public int N; public Mover() { FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; Bounds = new Rectangle(200, 200, 900, 560); TopMost = true; ShowInTaskbar = false; DoubleBuffered = true; }
    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics; using var br = new LinearGradientBrush(ClientRectangle, Color.MidnightBlue, Color.Orange, 30f); g.FillRectangle(br, ClientRectangle);
      int x = N * 6 % 700; g.FillEllipse(Brushes.Crimson, x, 130, 220, 220); g.FillRectangle(Brushes.White, 640 - x / 2, 380, 140, 90); using var f = new Font("Arial Black", 60); g.DrawString("LIVE " + N % 100, f, Brushes.White, 40, 20);
    }
  }
  /// "--quit logFile": start, run live, quit; any crash is logged.
  public static void QuitSoon(string file) {
    AppDomain.CurrentDomain.UnhandledException += (_, e) => File.AppendAllText(file, e.ExceptionObject + "\n\n");
    var app = new App { NoClipboard = true }; app.Panel.BeginInvoke(async () => {
      while (!app.Panel.Ready) await Task.Delay(20);
      app.SetArea(new Rectangle(200, 200, 300, 200)); app.Toggle(); for (int i = 0; i < 6; i++) { app.SetSettings(new Settings { Size = 4 + i * 2, Style = i % 4 }); await Task.Delay(Random.Shared.Next(5, 60)); } app.Quit(); });
    Application.Run(app);
  }
  /// "--load outFolder": frame rate with slow content, then with the graphics card kept busy like a demanding game.
  public static void Load(string dir, int span) {
    AppDomain.CurrentDomain.UnhandledException += (_, e) => File.AppendAllText(Path.Combine(dir, "crash.txt"), e.ExceptionObject + "\n\n");
    var log = new List<string>(); var app = new App { NoClipboard = true }; var mover = new Mover(); int step = 1; burnDone = false;
    async Task Go() {
      try {
        while (!app.Panel.Ready) await Task.Delay(50);
        app.Panel.Hide(); mover.Show();
        async Task Anim() { var sw = Stopwatch.StartNew(); double next = 0; while (!mover.IsDisposed) { if (step == 1 || sw.Elapsed.TotalMilliseconds >= next) { next = sw.Elapsed.TotalMilliseconds + 30; mover.N++; mover.Refresh(); } if (step == 1) await Task.Run(() => DwmFlush()); else await Task.Delay(1); } }
        var anim = Anim();
        app.SetSettings(new Settings { Size = 4 }); app.Toggle(); await Task.Delay(600);
        async Task Measure(string name) { int ms = span; var me = Process.GetCurrentProcess(); var cpu = me.TotalProcessorTime;
          var q = new System.Collections.Concurrent.ConcurrentQueue<long>(); long m0 = app.Current.Missed; int n0 = mover.N; app.Current.Times = q; await Task.Delay(ms); app.Current.Times = null;
          var t = q.ToArray(); var gaps = t.Zip(t.Skip(1), (x, y) => (y - x) * 1000.0 / Stopwatch.Frequency).OrderByDescending(x => x).ToArray();
          log.Add($"{name}: {t.Length * 1000.0 / ms:0} fps, content {(mover.N - n0) * 1000.0 / ms:0}, slowest 1% {(gaps.Length > 50 ? 1000 / gaps.Take(gaps.Length / 100 + 1).Average() : 0):0} fps, worst gap {gaps.FirstOrDefault():0.0} ms, missed {app.Current.Missed - m0}, to monitor {app.Current.ShowMs:0.0} ms, gpu {app.Current.Stats.gpu:0.00} ms");
        }
        foreach (var (n, s) in new[] { ("old best, dots 4px", new Settings { Size = 4, Clarity = 0 }), ("every pixel, dots 2px", new Settings { Size = 2, Lens = 200 }), ("letters 4px", new Settings { Style = 1, Size = 4 }), ("letters 3px, clear spot", new Settings { Style = 1, Size = 3, Lens = 200 }) }) { app.SetSettings(s); await Task.Delay(400); await Measure(n); }
        step = 5; await Measure("content at about 30 fps"); step = 1;
        foreach (int ms in new[] { 4, 10, 18 }) { burnDone = false; var th = new Thread(() => Burn(ms)) { IsBackground = true }; th.Start(); await Task.Delay(700); await Measure($"graphics card busy, {ms} ms game frames"); burnDone = true; th.Join(); }
        await Task.Delay(300); int k = 0; async Task Fiddle() { while (k >= 0) { app.SetSettings(new Settings { Style = k % 2, Size = 4 + k++ % 6 * 2 }.Fit()); await Task.Delay(40); } }
        var fid = Fiddle(); await Measure("dragging the size slider"); k = -1; await fid;
        app.SetSettings(new Settings { Style = 1, Size = 3, Instant = false }); await Task.Delay(500); await Measure("instant response off");
        app.Toggle(); mover.Dispose(); await anim.ContinueWith(_ => { });
      } catch (Exception e) { log.Add(e.ToString()); }
      File.WriteAllLines(Path.Combine(dir, "load.txt"), log); app.Quit();
    }
    app.Panel.BeginInvoke(() => { _ = Go(); }); Application.Run(app);
  }
  static volatile bool burnDone;
  static void Burn(int ms) {
    Vortice.Direct3D11.D3D11.D3D11CreateDevice(null, Vortice.Direct3D.DriverType.Hardware, 0, null, out Vortice.Direct3D11.ID3D11Device d).CheckError();
    using (d) {
      var c = d.ImmediateContext; Vortice.D3DCompiler.Compiler.Compile("RWTexture2D<float> o:register(u0); cbuffer C:register(b0){int n;int3 p;} [numthreads(8,8,1)] void M(uint3 i:SV_DispatchThreadID){float a=i.x*.001,b=i.y*.002;[loop]for(int k=0;k<n;k++){a=sin(a+b);b=cos(b*1.1+a);}o[i.xy]=a+b;}", "M", "x", "cs_5_0", out var blob, out _).CheckError();
      using var sh = d.CreateComputeShader(blob.AsBytes()); using var t = d.CreateTexture2D(new Vortice.Direct3D11.Texture2DDescription { Width = 1920, Height = 1080, MipLevels = 1, ArraySize = 1, Format = Vortice.DXGI.Format.R32_Float, SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), BindFlags = Vortice.Direct3D11.BindFlags.UnorderedAccess });
      using var u = d.CreateUnorderedAccessView(t); using var cb = d.CreateBuffer(new Vortice.Direct3D11.BufferDescription(16, Vortice.Direct3D11.BindFlags.ConstantBuffer)); using var q = d.CreateQuery(new Vortice.Direct3D11.QueryDescription(Vortice.Direct3D11.QueryType.Event));
      double n = 200; c.CSSetShader(sh); c.CSSetUnorderedAccessView(0, u); c.CSSetConstantBuffer(0, cb);
      while (!burnDone) {
        var sw = Stopwatch.StartNew(); unsafe { int* v = stackalloc int[4]; v[0] = (int)n; c.UpdateSubresource(cb, 0, null, (IntPtr)v, 0, 0); } c.Dispatch(240, 135, 1); c.End(q); c.Flush();
        while (c.GetData(q, IntPtr.Zero, 0, 0).Code != 0) Thread.Sleep(0);
        n = Math.Clamp(n * Math.Clamp(ms / sw.Elapsed.TotalMilliseconds, .7, 1.4), 10, 400000);
      }
    }
  }
  [DllImport("dwmapi.dll")] static extern int DwmFlush();
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
  [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
  [DllImport("user32.dll")] static extern IntPtr PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
  /// What window capture (Discord, Zoom, OBS) gets from a window, even one behind others.
  static Bitmap WindowPicture(Form f) {
    var b = new Bitmap(f.Width, f.Height); using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(f.Handle, dc, 2); g.ReleaseHdc(dc); } return b;
  }
  /// "--share outFolder": the sharing window shows the live picture, keeps updating behind other windows, and closes cleanly.
  public static void ShareCheck(string dir) {
    var log = new List<string>(); var app = new App { NoClipboard = true }; var mover = new Mover();
    async Task Go() {
      try {
        while (!app.Panel.Ready) await Task.Delay(50);
        app.Panel.Hide(); mover.Show(); bool run = true; async Task Anim() { while (run) { mover.N++; mover.Refresh(); await Task.Run(() => DwmFlush()); } } var anim = Anim();
        app.SetArea(Environment.GetEnvironmentVariable("ASCII_TEST_WHOLE") == "1" ? null : new Rectangle(200, 200, 900, 560)); app.SetSettings(new Settings { Style = 1, Size = 6 }); app.Toggle(); await Task.Delay(1500);
        long f0 = app.Current.Stats.frames; var sw = Stopwatch.StartNew(); await Task.Delay(1000); log.Add($"without sharing window: {(app.Current.Stats.frames - f0) / sw.Elapsed.TotalSeconds:0} fps");
        app.Share(); var share = Application.OpenForms.OfType<ShareForm>().First(); await Task.Delay(600);
        log.Add($"sharing window: visible {share.Visible}, client {share.ClientSize.Width}x{share.ClientSize.Height}, title \"{share.Text}\"");
        f0 = app.Current.Stats.frames; sw.Restart(); await Task.Delay(1000); log.Add($"with sharing window: {(app.Current.Stats.frames - f0) / sw.Elapsed.TotalSeconds:0} fps");
        var keep = new TaskCompletionSource<Bitmap>(); app.Current.Grab(b => keep.SetResult(b)); using var own = await keep.Task; own.Save(Path.Combine(dir, "overlay.png"));
        using (var a = WindowPicture(share)) a.Save(Path.Combine(dir, "share-front.png"));
        // behind the test window and the overlay: window capture should still see new frames
        share.Location = new Point(260, 260); SetWindowPos(share.Handle, (IntPtr)1, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); await Task.Delay(400);
        using var b1 = WindowPicture(share); await Task.Delay(300); using var b2 = WindowPicture(share);
        b1.Save(Path.Combine(dir, "share-behind-1.png")); b2.Save(Path.Combine(dir, "share-behind-2.png"));
        int diff = 0; for (int y = 40; y < b1.Height; y += 5) for (int x = 10; x < b1.Width; x += 5) if (b1.GetPixel(x, y) != b2.GetPixel(x, y)) diff++;
        log.Add($"behind other windows, changed points between two captures 0.3 s apart: {diff}");
        app.Toggle(); await Task.Delay(400); using (var c = WindowPicture(share)) c.Save(Path.Combine(dir, "share-live-off.png")); log.Add("live off, sharing window still open: " + share.Visible);
        app.Toggle(); await Task.Delay(500); using (var c = WindowPicture(share)) c.Save(Path.Combine(dir, "share-live-on-again.png"));
        share.Close(); await Task.Delay(300); log.Add($"after closing: visible {share.Visible}, disposed {share.IsDisposed}, live still on {app.Current != null}, share handle {app.Current.Share}");
        app.Share(); await Task.Delay(400); log.Add("reopened: " + share.Visible); app.Share(); await Task.Delay(200); log.Add("hotkey again closes: " + !share.Visible);
        run = false; await anim; mover.Dispose();
      } catch (Exception e) { log.Add(e.ToString()); }
      File.WriteAllLines(Path.Combine(dir, "share.txt"), log); app.Quit();
    }
    app.Panel.BeginInvoke(() => { _ = Go(); }); Application.Run(app);
  }
  [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr h);
  [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
  [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint op);
  static Bitmap Blt(Form f) {
    var b = new Bitmap(f.Width, f.Height); using (var g = Graphics.FromImage(b)) { var d = g.GetHdc(); var w = GetWindowDC(f.Handle); BitBlt(d, 0, 0, f.Width, f.Height, w, 0, 0, 0x00CC0020 | 0x40000000); ReleaseDC(f.Handle, w); g.ReleaseHdc(d); } return b;
  }
  static Bitmap Print(Form f, uint flags) { var b = new Bitmap(f.Width, f.Height); using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); PrintWindow(f.Handle, dc, flags); g.ReleaseHdc(dc); } return b; }
  /// "--methods outFolder": which ways of capturing one window see it move. Each is grabbed twice, 0.3 s apart.
  public static void Methods(string dir) {
    var log = new List<string>(); var app = new App { NoClipboard = true }; var mover = new Mover();
    async Task Go() {
      try {
        while (!app.Panel.Ready) await Task.Delay(50);
        app.Panel.Hide(); mover.Show(); bool run = true; async Task Anim() { while (run) { mover.N++; mover.Refresh(); await Task.Run(() => DwmFlush()); } } var anim = Anim();
        app.SetArea(new Rectangle(200, 200, 900, 560)); app.SetSettings(new Settings { Style = 1, Size = 6 }); app.Toggle(); await Task.Delay(1000);
        app.Share(); var share = Application.OpenForms.OfType<ShareForm>().First(); await Task.Delay(600);
        async Task Try(string where) {
          foreach (var (name, grab) in new (string, Func<Bitmap>)[] { ("BitBlt window", () => Blt(share)), ("PrintWindow plain", () => Print(share, 0)), ("PrintWindow full content", () => Print(share, 2)) }) {
            using var a = grab(); await Task.Delay(300); using var b = grab();
            int diff = 0, dark = 0, n = 0; for (int y = 40; y < a.Height - 8; y += 5) for (int x = 10; x < a.Width - 8; x += 5) { n++; var c = b.GetPixel(x, y); if (a.GetPixel(x, y) != c) diff++; if (c.R + c.G + c.B < 30) dark++; }
            b.Save(Path.Combine(dir, $"{where}-{name}.png".Replace(' ', '_'))); log.Add($"{where}, {name}: {100.0 * diff / n:0}% changed, {100.0 * dark / n:0}% black");
          }
        }
        share.Location = new Point(1300, 200); await Task.Delay(400); await Try("in view");
        share.Location = new Point(260, 260); SetWindowPos(share.Handle, (IntPtr)1, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); await Task.Delay(400); await Try("behind");
        share.WindowState = FormWindowState.Minimized; await Task.Delay(400); await Try("minimised"); share.WindowState = FormWindowState.Normal;
        run = false; await anim; mover.Dispose();
      } catch (Exception e) { log.Add(e.ToString()); }
      File.WriteAllLines(Path.Combine(dir, "methods.txt"), log); app.Quit();
    }
    app.Panel.BeginInvoke(() => { _ = Go(); }); Application.Run(app);
  }
  public static void Run(string dir) {
    var log = new List<string>(); var app = new App(); var me = Process.GetCurrentProcess(); var mover = new Mover();
    async Task Go() {
      try {
        while (!app.Panel.Ready) await Task.Delay(50);
        await Task.Delay(400);
        using (var fs = File.Create(Path.Combine(dir, "panel.png"))) await app.Panel.Web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, fs);
        app.Panel.Hide(); mover.Show(); bool moving = true;
        async Task Anim() { while (!mover.IsDisposed) { if (moving) { mover.N++; mover.Refresh(); } await Task.Run(() => DwmFlush()); } }
        _ = Anim();
        async Task Measure(string name, int ms) {
          await Task.Delay(400); if (app.Current == null) { log.Add(name + ": STOPPED"); return; }
          me.Refresh(); var a = app.Current.Stats; var cpu = me.TotalProcessorTime; var sw = Stopwatch.StartNew(); int n0 = mover.N; await Task.Delay(ms);
          me.Refresh(); var b = app.Current.Stats; log.Add($"{name}: {(b.frames - a.frames) / sw.Elapsed.TotalSeconds:0} fps (content {(mover.N - n0) / sw.Elapsed.TotalSeconds:0}), gpu {b.gpu:0.000} ms, capture-to-present {b.lag:0.00} ms (waiting for Windows {app.Current.WaitMs:0.00}), last change {app.Current.LastChange}, cpu {(me.TotalProcessorTime - cpu).TotalMilliseconds / sw.ElapsedMilliseconds * 100:0.0}% of one core");
        }
        async Task Save(string name) { var t = new TaskCompletionSource(); app.Current.Grab(b => { b.Save(Path.Combine(dir, name)); b.Dispose(); t.SetResult(); }); await Task.WhenAny(t.Task, Task.Delay(2000)); }
        app.SetArea(new Rectangle(200, 200, 900, 560)); app.SetSettings(new Settings { Size = 6 }); app.Toggle();
        await Measure("area braille", 1200);
        log.Add("clicks reach the window underneath: " + (WindowFromPoint(new Point(650, 480)) == mover.Handle));
        SetWindowDisplayAffinity(app.Overlay.Handle, 0); await Task.Delay(120); // let one screenshot see the overlay, to prove it is on the monitor
        using (var shot = new Bitmap(900, 560)) { using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(200, 200, 0, 0, shot.Size); shot.Save(Path.Combine(dir, "on-monitor.png")); }
        SetWindowDisplayAffinity(app.Overlay.Handle, 0x11); await Task.Delay(150); await Save("live-a.png"); await Task.Delay(300); await Save("live-b.png");
        app.SetSettings(new Settings { Style = 1, Size = 8 }); await Task.Delay(300); await Save("live-shaped.png");
        app.Folder = Path.Combine(dir, "shots"); app.NoClipboard = true; async Task<string> Count(int want) { for (int i = 0; i < 60 && (!Directory.Exists(app.Folder) || Directory.GetFiles(app.Folder).Length < want); i++) await Task.Delay(50); await Task.Delay(150); return (Directory.Exists(app.Folder) ? Directory.GetFiles(app.Folder).Length : 0) + " of " + want; }
        Bitmap Seen() { var r = app.Overlay.Bounds; var b = new Bitmap(r.Width, r.Height); using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size); return b; }
        double Differ(Bitmap p, Bitmap q) { int n = 0, d = 0; for (int y = 0; y < p.Height; y += 7) for (int x = 0; x < p.Width; x += 7) { n++; var c = p.GetPixel(x, y); var e = q.GetPixel(x, y); if (Math.Abs(c.R - e.R) + Math.Abs(c.G - e.G) + Math.Abs(c.B - e.B) > 24) d++; } return Math.Round(100.0 * d / n, 1); }
        var keep = new TaskCompletionSource<Bitmap>();
        app.Freeze(); await Task.Delay(400); using var f1 = Seen(); f1.Save(Path.Combine(dir, "frozen.png")); app.Current.Grab(b => keep.SetResult(b)); using var f2 = await keep.Task;
        await Task.Delay(700); using var f3 = Seen(); log.Add($"frozen: capture differs from the overlay's own picture by {Differ(f1, f2)}%, and after 0.7 s by {Differ(f1, f3)}%");
        if (Snipper) {
          keybd_event(0x5B, 0, 0, 0); keybd_event(0x10, 0, 0, 0); keybd_event(0x53, 0, 0, 0); keybd_event(0x53, 0, 2, 0); keybd_event(0x10, 0, 2, 0); keybd_event(0x5B, 0, 2, 0);
          await Task.Delay(2500); app.Overlay.Hide(); await Task.Delay(300); using (var s = Seen()) s.Save(Path.Combine(dir, "snipping-tool.png"));
          keybd_event(0x1B, 0, 0, 0); keybd_event(0x1B, 0, 2, 0); await Task.Delay(600); app.Overlay.Show();
        }
        app.Freeze(); await Task.Delay(700); await Save("thawed.png"); using (var s = Seen()) s.Save(Path.Combine(dir, "thawed-capture.png")); long c0 = app.Current.Content; await Task.Delay(500); log.Add("new frames in half a second after unfreezing: " + (app.Current.Content - c0));
        app.Freeze(); app.Freeze(); app.Freeze(); await Task.Delay(400); log.Add("three quick presses, frozen: " + app.Current.Frozen); using (var s = Seen()) log.Add($"and visible to capture: {Differ(s, f1) < 100}"); app.Freeze(); await Task.Delay(400);
        app.Screenshot(); log.Add("screenshot while live: " + await Count(1)); app.Toggle(); app.Screenshot(); log.Add("screenshot while off: " + await Count(2));
        await app.Panel.Web.CoreWebView2.ExecuteScriptAsync("fetch('looks/dots.png').then(r => r.blob()).then(async b => { await openPicture(new File([b], 'x.png', { type: 'image/png' })); $('renderBtn').click(); })"); log.Add("picture saved as ASCII: " + await Count(3)); app.Toggle();
        app.SetArea(null); app.SetSettings(new Settings { Size = 4 }); await Measure("whole screen braille 4px", 1500);
        app.SetSettings(new Settings { Style = 1, Size = 6 }); await Measure("whole screen shaped 6px", 1500);
        moving = false; await Measure("whole screen, test window still", 1500);
        app.Toggle(); app.NoClipboard = true; string snipped = null; app.Spy = e => { if (e.GetProperty("t").GetString() == "copy") snipped = e.GetProperty("label").GetString(); };
        async Task Drag() { PickForm f = null; while ((f = Application.OpenForms.OfType<PickForm>().FirstOrDefault()) == null || !f.Visible) await Task.Delay(30); await Task.Delay(250); IntPtr P(int x, int y) => (IntPtr)(y << 16 | x);
          PostMessage(f.Handle, 0x201, 1, P(220, 210)); PostMessage(f.Handle, 0x200, 1, P(700, 500)); PostMessage(f.Handle, 0x202, 0, P(1080, 740)); }
        _ = Drag(); app.Snip(); for (int i = 0; i < 40 && snipped == null; i++) await Task.Delay(50); log.Add("mouse snip: " + (snipped ?? "FAILED")); mover.Dispose();
        var got = new TaskCompletionSource<string>(); app.Spy = e => { if (e.GetProperty("t").GetString() == "copy") got.TrySetResult(e.GetProperty("label").GetString() + "\n" + e.GetProperty("text").GetString()); };
        app.NoClipboard = true; var sn = Stopwatch.StartNew(); using (var img = new Bitmap(Path.Combine(dir, "live-a.png"))) app.SendSnip(img);
        await Task.WhenAny(got.Task, Task.Delay(5000)); log.Add($"snip: {sn.ElapsedMilliseconds} ms\n" + (got.Task.IsCompleted ? got.Task.Result : "NOTHING CAME BACK"));
      } catch (Exception e) { log.Add(e.ToString()); }
      File.WriteAllLines(Path.Combine(dir, "log.txt"), log); app.Quit();
    }
    app.Panel.BeginInvoke(() => { _ = Go(); }); Application.Run(app);
  }
}
