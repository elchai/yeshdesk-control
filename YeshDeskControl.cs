// תוסף השליטה של YeshDesk ל-Windows.
// מקשיב רק במחשב הזה (localhost), מקבל פקודות רק מהאתר yeshdesk.web.app, ומציג תמיד מי שולט.
// עצירה: כפתור בחלון, סגירת החלון או שלוש לחיצות Esc במקלדת של המחשב הזה.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("YeshDesk Control")]
[assembly: AssemblyProduct("YeshDesk")]
[assembly: AssemblyCompany("Dag HaZahav - daghazahav.com")]
[assembly: AssemblyDescription("YeshDesk remote support: mouse and keyboard control helper")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

static class Native {
  [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Explicit)] public struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
  [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public UNION u; }
  [StructLayout(LayoutKind.Sequential)] public struct KBDLL { public uint vk, scan, flags, time; public IntPtr extra; }
  public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
  [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
  [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
}

// שכבה שקופה מעל המסך: לייזר וציור של מי שעוזר. קליקים עוברים דרכה.
class Overlay : Form {
  readonly List<float[]> strokes = new List<float[]>();
  float lx = -1, ly = -1;
  readonly System.Windows.Forms.Timer hide = new System.Windows.Forms.Timer();
  public Overlay() {
    FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
    StartPosition = FormStartPosition.Manual; BackColor = Color.Black; TransparencyKey = Color.Black; DoubleBuffered = true;
    hide.Tick += delegate { hide.Stop(); lx = -1; strokes.Clear(); Hide(); };
  }
  protected override bool ShowWithoutActivation { get { return true; } }
  protected override CreateParams CreateParams {
    get { var p = base.CreateParams; p.ExStyle |= 0x20 | 0x80 | 0x08000000; return p; } // TRANSPARENT | TOOLWINDOW | NOACTIVATE
  }
  void Present(Rectangle screen, int ms) {
    if (Bounds != screen) Bounds = screen;
    if (!Visible) Show();
    hide.Stop(); hide.Interval = ms; hide.Start(); Invalidate();
  }
  public void Laser(Rectangle s, double x, double y) { lx = (float)x; ly = (float)y; Present(s, strokes.Count > 0 ? 8000 : 1200); }
  public void Stroke(Rectangle s, double x1, double y1, double x2, double y2) {
    strokes.Add(new[] { (float)x1, (float)y1, (float)x2, (float)y2 });
    if (strokes.Count > 5000) strokes.RemoveAt(0);
    Present(s, 8000);
  }
  public void Clear() { strokes.Clear(); lx = -1; hide.Stop(); Hide(); }
  protected override void OnPaint(PaintEventArgs e) {
    using (var pen = new Pen(Color.FromArgb(255, 45, 85), 5)) {
      pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
      foreach (var k in strokes) e.Graphics.DrawLine(pen, k[0] * Width, k[1] * Height, k[2] * Width, k[3] * Height);
    }
    if (lx >= 0) using (var b = new SolidBrush(Color.FromArgb(255, 45, 85))) e.Graphics.FillEllipse(b, lx * Width - 11, ly * Height - 11, 22, 22);
  }
}

class MainForm : Form {
  public const int Port = 3849;
  const string Origin = "https://yeshdesk.web.app";
  readonly string devOrigin = Environment.GetEnvironmentVariable("YESHDESK_DEV_ORIGIN");
  readonly bool dryRun = Environment.GetEnvironmentVariable("YESHDESK_DRY_RUN") == "1";
  readonly Label title = new Label(), sub = new Label();
  readonly Button stop = new Button();
  readonly Overlay overlay = new Overlay();
  readonly HttpListener http = new HttpListener();
  readonly HashSet<string> buttonsDown = new HashSet<string>();
  readonly List<DateTime> esc = new List<DateTime>();
  Native.HookProc hookRef;
  bool active, control, blocked;
  string peer = "";
  int screenIndex = -1;
  public readonly List<string> Log = new List<string>();

  public MainForm() {
    Text = "תוסף השליטה - YeshDesk"; RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
    ClientSize = new Size(380, 176); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
    StartPosition = FormStartPosition.Manual; BackColor = Color.FromArgb(10, 24, 48); ForeColor = Color.White; TopMost = true;
    var wa = Screen.PrimaryScreen.WorkingArea; Location = new Point(wa.Left + 24, wa.Bottom - Height - 24);
    try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
    title.SetBounds(16, 16, 348, 30); title.Font = new Font("Segoe UI", 13, FontStyle.Bold);
    sub.SetBounds(16, 48, 348, 48); sub.Font = new Font("Segoe UI", 10); sub.ForeColor = Color.FromArgb(169, 189, 216);
    stop.SetBounds(16, 112, 348, 46); stop.Font = new Font("Segoe UI", 12, FontStyle.Bold); stop.FlatStyle = FlatStyle.Flat;
    stop.FlatAppearance.BorderSize = 0; stop.ForeColor = Color.White;
    stop.Click += delegate { if (blocked) { blocked = false; Render(); } else StopControl(); };
    Controls.AddRange(new Control[] { title, sub, stop });
    Render();
    var h = overlay.Handle;
    Load += delegate { StartServer(); hookRef = Hook; Native.SetWindowsHookEx(13, hookRef, Native.GetModuleHandle(null), 0); };
    FormClosing += delegate { ReleaseAll(); try { http.Stop(); } catch { } };
  }

  void Render() {
    if (blocked) { title.Text = "השליטה נעצרה"; sub.Text = "העכבר והמקלדת בידיים שלכם בלבד."; stop.Text = "לאפשר שליטה מחדש"; stop.BackColor = Color.FromArgb(61, 134, 224); }
    else if (active && !control) { title.Text = peer + " רואה את המסך"; sub.Text = "העכבר והמקלדת בידיים שלכם בלבד."; stop.Text = "עצירת השליטה"; stop.BackColor = Color.FromArgb(40, 58, 92); }
    else if (active) { title.Text = peer + " בשליטה עכשיו"; sub.Text = "לעצירה מיידית לחצו על הכפתור\nאו שלוש פעמים Esc במקלדת."; stop.Text = "עצירת השליטה"; stop.BackColor = Color.FromArgb(200, 40, 50); }
    else { title.Text = "תוסף השליטה מוכן"; sub.Text = "השליטה מתחילה רק אחרי שתאשרו אותה\nבדף של YeshDesk."; stop.Text = "עצירת השליטה"; stop.BackColor = Color.FromArgb(40, 58, 92); }
  }

  void StopControl() { blocked = true; ReleaseAll(); overlay.Clear(); Render(); }

  IntPtr Hook(int code, IntPtr w, IntPtr l) {
    if (code >= 0 && (int)w == 0x100 && control && !blocked) {
      var k = (Native.KBDLL)Marshal.PtrToStructure(l, typeof(Native.KBDLL));
      bool injected = (k.flags & 0x10) != 0;
      if (k.vk == 0x1B && !injected) {
        var now = DateTime.UtcNow;
        esc.RemoveAll(t => (now - t).TotalMilliseconds > 1500); esc.Add(now);
        if (esc.Count >= 3) { esc.Clear(); BeginInvoke((Action)StopControl); }
      }
    }
    return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
  }

  void StartServer() {
    try { http.Prefixes.Add("http://localhost:" + Port + "/"); http.Start(); }
    catch (HttpListenerException) {
      MessageBox.Show(this, "תוסף השליטה כבר פתוח במחשב הזה.", "YeshDesk", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
      Close(); return;
    }
    var t = new Thread(Serve); t.IsBackground = true; t.Start();
  }

  void Serve() {
    while (http.IsListening) {
      HttpListenerContext c;
      try { c = http.GetContext(); } catch { return; }
      try { HandleRequest(c); } catch { try { c.Response.Abort(); } catch { } }
    }
  }

  static void Reply(HttpListenerContext c, int status, object body) {
    var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
    c.Response.StatusCode = status; c.Response.ContentType = "application/json; charset=utf-8";
    c.Response.OutputStream.Write(bytes, 0, bytes.Length); c.Response.Close();
  }

  void HandleRequest(HttpListenerContext c) {
    string origin = c.Request.Headers["Origin"] ?? "";
    bool ok = origin == Origin || (!string.IsNullOrEmpty(devOrigin) && origin == devOrigin);
    if (!ok) { Reply(c, 403, new { ok = false }); return; }
    c.Response.Headers["Access-Control-Allow-Origin"] = origin;
    c.Response.Headers["Vary"] = "Origin";
    if (c.Request.HttpMethod == "OPTIONS") {
      c.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST";
      c.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
      c.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
      c.Response.Headers["Access-Control-Allow-Local-Network"] = "true";
      c.Response.Headers["Access-Control-Max-Age"] = "600";
      c.Response.StatusCode = 204; c.Response.Close(); return;
    }
    string path = c.Request.Url.AbsolutePath;
    if (path == "/health") {
      var list = new List<object>();
      foreach (var s in Screen.AllScreens) list.Add(new { width = s.Bounds.Width, height = s.Bounds.Height, primary = s.Primary });
      Reply(c, 200, new { ok = true, version = "1.1.0", blocked = blocked, screens = list }); return;
    }
    if (c.Request.HttpMethod != "POST") { Reply(c, 404, new { ok = false }); return; }
    if (c.Request.ContentLength64 < 0 || c.Request.ContentLength64 > 262144) { Reply(c, 413, new { ok = false }); return; }
    string body;
    using (var r = new StreamReader(c.Request.InputStream, Encoding.UTF8)) body = r.ReadToEnd();
    object data = new JavaScriptSerializer().DeserializeObject(body);
    if (path == "/session") {
      var d = (Dictionary<string, object>)data;
      Invoke((Action)delegate {
        active = Bool(d, "active"); control = active && Bool(d, "control");
        peer = Str(d, "peer"); if (peer.Length > 24) peer = peer.Substring(0, 24);
        screenIndex = d.ContainsKey("screen") ? (int)Num(d, "screen") : -1;
        if (!control) ReleaseAll();
        if (!active) overlay.Clear();
        Render();
      });
      Reply(c, 200, new { ok = true, blocked = blocked }); return;
    }
    if (path == "/input") {
      if (blocked || !active) { Reply(c, 409, new { ok = false, blocked = blocked }); return; }
      var events = data as object[];
      if (events != null) Invoke((Action)delegate { foreach (var e in events) if (active && !blocked) Dispatch(e as Dictionary<string, object>); });
      Reply(c, 200, new { ok = true }); return;
    }
    Reply(c, 404, new { ok = false });
  }

  static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
  static bool Bool(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }
  static double Num(Dictionary<string, object> d, string k) { object v; double n; return d.TryGetValue(k, out v) && v != null && double.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n) && !double.IsNaN(n) && !double.IsInfinity(n) ? n : 0; }
  static double Unit(Dictionary<string, object> d, string k) { return Math.Max(0, Math.Min(1, Num(d, k))); }
  Rectangle Target() { var a = Screen.AllScreens; return screenIndex >= 0 && screenIndex < a.Length ? a[screenIndex].Bounds : Screen.PrimaryScreen.Bounds; }

  void MoveTo(Dictionary<string, object> e) {
    var s = Target();
    int x = s.Left + (int)Math.Round(Unit(e, "x") * (s.Width - 1)), y = s.Top + (int)Math.Round(Unit(e, "y") * (s.Height - 1));
    if (!dryRun) Native.SetCursorPos(x, y);
  }

  void Dispatch(Dictionary<string, object> e) {
    if (e == null) return;
    string kind = Str(e, "kind");
    if (!control && kind != "laser" && kind != "stroke" && kind != "clear") return;
    if (dryRun) Console.WriteLine(new JavaScriptSerializer().Serialize(e));
    switch (kind) {
      case "move": MoveTo(e); break;
      case "mouse_down": MoveTo(e); MouseButton(Str(e, "button"), true); break;
      case "mouse_up": MoveTo(e); MouseButton(Str(e, "button"), false); break;
      case "wheel": Mouse(0x0800, (int)Math.Max(-1200, Math.Min(1200, -Num(e, "deltaY")))); break;
      case "key": Key(e); break;
      case "combo": Combo(Str(e, "combo")); break;
      case "laser": overlay.Laser(Target(), Unit(e, "x"), Unit(e, "y")); break;
      case "stroke": overlay.Stroke(Target(), Unit(e, "x1"), Unit(e, "y1"), Unit(e, "x2"), Unit(e, "y2")); break;
      case "clear": overlay.Clear(); break;
    }
  }

  void Send(Native.INPUT i) { if (!dryRun) Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT))); }
  void Mouse(uint flags, int data) { var i = new Native.INPUT { type = 0 }; i.u.mi.dwFlags = flags; i.u.mi.mouseData = data; Send(i); }
  void MouseButton(string b, bool down) {
    if (b != "right" && b != "middle") b = "left";
    if (down) buttonsDown.Add(b); else if (!buttonsDown.Remove(b)) return;
    Mouse(b == "right" ? (down ? 0x08u : 0x10u) : b == "middle" ? (down ? 0x20u : 0x40u) : (down ? 0x02u : 0x04u), 0);
  }
  void ReleaseAll() { foreach (var b in new List<string>(buttonsDown)) MouseButton(b, false); }

  void Vk(ushort vk, bool up) {
    var i = new Native.INPUT { type = 1 }; i.u.ki.wVk = vk;
    bool ext = (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x5B;
    i.u.ki.dwFlags = (up ? 2u : 0u) | (ext ? 1u : 0u); Send(i);
  }
  void Chord(ushort vk, params ushort[] mods) {
    foreach (var m in mods) Vk(m, false);
    Vk(vk, false); Vk(vk, true);
    for (int n = mods.Length - 1; n >= 0; n--) Vk(mods[n], true);
  }
  void Unicode(string s) {
    foreach (char ch in s) foreach (uint f in new[] { 4u, 6u }) { var i = new Native.INPUT { type = 1 }; i.u.ki.wScan = ch; i.u.ki.dwFlags = f; Send(i); }
  }

  static readonly Dictionary<string, ushort> Special = new Dictionary<string, ushort> {
    {"Enter",0x0D},{"Backspace",0x08},{"Delete",0x2E},{"Tab",0x09},{"Escape",0x1B},{"ArrowLeft",0x25},{"ArrowUp",0x26},{"ArrowRight",0x27},{"ArrowDown",0x28},
    {"Home",0x24},{"End",0x23},{"PageUp",0x21},{"PageDown",0x22},{"Insert",0x2D},
    {"F1",0x70},{"F2",0x71},{"F3",0x72},{"F4",0x73},{"F5",0x74},{"F6",0x75},{"F7",0x76},{"F8",0x77},{"F9",0x78},{"F10",0x79},{"F11",0x7A},{"F12",0x7B}
  };
  void Key(Dictionary<string, object> e) {
    string key = Str(e, "key"), code = Str(e, "code");
    bool ctrl = Bool(e, "ctrl"), alt = Bool(e, "alt"), shift = Bool(e, "shift");
    ushort vk;
    var mods = new List<ushort>();
    if (ctrl) mods.Add(0x11); if (alt) mods.Add(0x12);
    if (Special.TryGetValue(key, out vk)) { if (shift) mods.Add(0x10); Chord(vk, mods.ToArray()); return; }
    if (key.Length < 1 || key.Length > 2 || (key.Length == 2 && !char.IsHighSurrogate(key[0]))) return;
    if (ctrl != alt) { // קיצור לפי מיקום המקש, כדי שיעבוד גם כשהמקלדת בעברית
      if (code.Length == 4 && code.StartsWith("Key")) vk = code[3];
      else if (code.Length == 6 && code.StartsWith("Digit")) vk = code[5];
      else return;
      if (shift) mods.Add(0x10); Chord(vk, mods.ToArray()); return;
    }
    Unicode(key);
  }
  void Combo(string c) {
    switch (c) {
      case "ctrl+c": Chord(0x43, 0x11); break;
      case "ctrl+v": Chord(0x56, 0x11); break;
      case "ctrl+z": Chord(0x5A, 0x11); break;
      case "ctrl+a": Chord(0x41, 0x11); break;
      case "alt+tab": Chord(0x09, 0x12); break;
      case "win+r": Chord(0x52, 0x5B); break;
      case "win+d": Chord(0x44, 0x5B); break;
      case "ctrl+shift+esc": Chord(0x1B, 0x11, 0x10); break;
    }
  }

  [STAThread] static void Main() {
    Native.SetProcessDPIAware();
    Application.EnableVisualStyles();
    Application.Run(new MainForm());
  }
}
