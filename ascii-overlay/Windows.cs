using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

static class Win {
  [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint key);
  [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
  [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
  [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
  /// Keeps our windows out of the captured picture, so the overlay never sees itself.
  public static void HideFromCapture(Form f) { if (!SetWindowDisplayAffinity(f.Handle, 0x11)) throw new Exception("This needs Windows 10 version 2004 or newer."); }
  public static void ShowToCapture(Form f) => SetWindowDisplayAffinity(f.Handle, 0);
  public static void Top(Form f) { if (f is { IsDisposed: false, Visible: true }) SetWindowPos(f.Handle, -1, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200); }
}

/// Full-size window that the mouse and keyboard pass straight through.
sealed class OverlayForm : Form {
  public OverlayForm(Rectangle r) { FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; ShowInTaskbar = false; Bounds = r; BackColor = Color.Black; SetStyle(ControlStyles.Opaque, true); }
  protected override bool ShowWithoutActivation => true;
  // layered, transparent to the mouse, topmost, tool window, never activated
  protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000; return p; } }
  protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Win.SetLayeredWindowAttributes(Handle, 0, 255, 2); Win.HideFromCapture(this); }
  protected override void OnPaintBackground(PaintEventArgs e) { }
}

/// An ordinary window showing the live ASCII picture. Screen sharing can capture it, unlike the overlay.
/// Closing it only hides it, so the live loop never draws into a window that is gone. With live off it keeps the last frame.
sealed class ShareForm : Form {
  public Action Closed1; Size shape; public Size Shape => shape;
  public ShareForm(Icon ic) {
    Text = "ASCII overlay - share this window"; Icon = ic; BackColor = Color.Black; AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; MinimumSize = new Size(240, 160);
    SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
  }
  protected override void OnPaintBackground(PaintEventArgs e) { }
  protected override void OnPaint(PaintEventArgs e) { }
  /// Matches the picture's shape and puts the window at half the picture's size, in the middle of the cursor's screen.
  public void Fit(Size picture) {
    shape = picture; var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
    int cw = Math.Min(picture.Width / 2, wa.Width * 2 / 3), ch = cw * picture.Height / Math.Max(1, picture.Width);
    ClientSize = new Size(cw, ch); Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
  }
  protected override void OnFormClosing(FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); Closed1?.Invoke(); } base.OnFormClosing(e); }
  [StructLayout(LayoutKind.Sequential)] struct R { public int L, T, Rt, B; }
  /// Keeps the picture's shape while the window is dragged bigger or smaller, so nothing looks squashed.
  protected override void WndProc(ref Message m) {
    if (m.Msg == 0x214 && shape.Width > 0 && shape.Height > 0) { // WM_SIZING
      var r = Marshal.PtrToStructure<R>(m.LParam); int fw = Width - ClientSize.Width, fh = Height - ClientSize.Height, edge = (int)m.WParam;
      int cw = r.Rt - r.L - fw, ch = r.B - r.T - fh;
      if (edge is 3 or 6) cw = ch * shape.Width / shape.Height; else ch = cw * shape.Height / shape.Width; // top or bottom edge: height leads
      if (edge is 1 or 4 or 7) r.L = r.Rt - cw - fw; else r.Rt = r.L + cw + fw;
      if (edge is 3 or 4 or 5) r.T = r.B - ch - fh; else r.B = r.T + ch + fh;
      Marshal.StructureToPtr(r, m.LParam, false); m.Result = 1; return;
    }
    base.WndProc(ref m);
  }
}

/// Frozen, dimmed copy of the screen to drag a box on. Esc or right-click cancels.
sealed class PickForm : Form {
  static readonly Color Paper = Color.FromArgb(247, 229, 139), Ink = Color.FromArgb(29, 42, 120);
  readonly Bitmap shot, dim; readonly string hint; Point a, b; bool down; public Rectangle Picked;
  public PickForm(Screen sc, string hint) {
    this.hint = hint; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; ShowInTaskbar = false; TopMost = true; Bounds = sc.Bounds; DoubleBuffered = true; Cursor = Cursors.Cross; KeyPreview = true;
    shot = new Bitmap(sc.Bounds.Width, sc.Bounds.Height, PixelFormat.Format32bppPArgb); using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(sc.Bounds.Location, Point.Empty, sc.Bounds.Size);
    dim = new Bitmap(shot); using (var g = Graphics.FromImage(dim)) using (var br = new SolidBrush(Color.FromArgb(120, 10, 14, 50))) g.FillRectangle(br, 0, 0, dim.Width, dim.Height);
  }
  public Bitmap Crop() => shot.Clone(Picked, PixelFormat.Format32bppArgb);
  Rectangle Box => Rectangle.Intersect(Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), ClientRectangle);
  protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }
  protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; } a = b = e.Location; down = true; Invalidate(); }
  protected override void OnMouseMove(MouseEventArgs e) { if (!down) return; var o = Box; b = e.Location; var n = Rectangle.Union(o, Box); n.Inflate(4, 4); Invalidate(n); }
  protected override void OnMouseUp(MouseEventArgs e) { if (!down) return; down = false; Picked = Box; DialogResult = Picked.Width > 12 && Picked.Height > 12 ? DialogResult.OK : DialogResult.Cancel; }
  protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; }
  protected override void OnPaintBackground(PaintEventArgs e) { }
  protected override void OnPaint(PaintEventArgs e) {
    var g = e.Graphics; g.DrawImage(dim, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
    var r = Box; if (r.Width > 0 && r.Height > 0) { g.DrawImage(shot, r, r, GraphicsUnit.Pixel); using var p = new Pen(Paper, 2); g.DrawRectangle(p, r); }
    if (down) return;
    using var f = new Font("Bahnschrift", 15); var sz = g.MeasureString(hint, f); var q = new RectangleF((Width - sz.Width) / 2 - 18, 40, sz.Width + 36, sz.Height + 20);
    using var bg = new SolidBrush(Paper); using var ink = new SolidBrush(Ink); g.FillRectangle(bg, q); g.DrawString(hint, f, ink, q.X + 18, q.Y + 10);
  }
  protected override void Dispose(bool d) { if (d) { shot.Dispose(); dim.Dispose(); } base.Dispose(d); }
}

/// Short message near the bottom of the screen.
sealed class Toast : Form {
  readonly System.Windows.Forms.Timer t = new() { Interval = 2400 };
  public Toast() { FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; BackColor = Color.FromArgb(247, 229, 139); ForeColor = Color.FromArgb(29, 42, 120); Font = new Font("Bahnschrift", 13); t.Tick += (_, _) => { t.Stop(); Hide(); }; }
  protected override bool ShowWithoutActivation => true;
  protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000 | 0x20 | 0x8; return p; } }
  protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Win.HideFromCapture(this); }
  public void Say(string s) {
    Text = s; var sz = TextRenderer.MeasureText(s, Font); var wa = Screen.FromPoint(Cursor.Position).WorkingArea; Size = new Size(sz.Width + 44, sz.Height + 26);
    Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Bottom - Height - 36); t.Stop(); t.Start(); if (!Visible) Show(); Invalidate(); Win.Top(this);
  }
  protected override void OnPaint(PaintEventArgs e) => TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
}

/// The control panel. Closing it only hides it; the tray icon brings it back.
sealed class PanelForm : Form {
  public readonly WebView2 Web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(247, 229, 139) }; public bool Quitting, Ready;
  public PanelForm(Icon ic) { Text = "ASCII overlay"; Icon = ic; BackColor = Color.FromArgb(247, 229, 139); StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; Controls.Add(Web); }
  protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Win.HideFromCapture(this); }
  public void Place() { float k = DeviceDpi / 96f; var wa = Screen.PrimaryScreen.WorkingArea; Size = new Size((int)(452 * k), Math.Min((int)(1010 * k), wa.Height - 40)); Location = new Point(wa.Right - Width - 20, wa.Top + 20); }
  protected override void OnFormClosing(FormClosingEventArgs e) { if (!Quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } base.OnFormClosing(e); }
  public async Task Start(Action<JsonElement> got) {
    var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppContext.BaseDirectory, "data")); await Web.EnsureCoreWebView2Async(env);
    var c = Web.CoreWebView2; c.Settings.AreDefaultContextMenusEnabled = false; c.Settings.IsStatusBarEnabled = false; c.Settings.IsZoomControlEnabled = false;
    c.SetVirtualHostNameToFolderMapping("overlay.example", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
    c.WebMessageReceived += (_, e) => { using var d = JsonDocument.Parse(e.WebMessageAsJson); got(d.RootElement.Clone()); };
    c.Navigate("https://overlay.example/panel.html");
  }
  public void Send(object o) { if (Ready) Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); }
}
