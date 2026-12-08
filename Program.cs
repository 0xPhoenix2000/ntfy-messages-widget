using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace NtfyWidget;

// Started two ways:
//  * by the Widgets board with -RegisterProcessAsComServer: serve the widget until none is pinned;
//  * by you (Start menu, or the widget's Settings button): show the settings window.
static class Program
{
    public static readonly ManualResetEvent Exit = new(false);

    [DllImport("ole32.dll")]
    static extern int CoRegisterClassObject(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
        [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
        uint dwClsContext, uint flags, out uint lpdwRegister);

    [DllImport("ole32.dll")]
    static extern int CoRevokeClassObject(uint dwRegister);

    const uint CLSCTX_LOCAL_SERVER = 0x4;
    const uint REGCLS_MULTIPLEUSE = 1;

    [MTAThread]
    static void Main(string[] args)
    {
        ComWrappersSupport.InitializeComWrappers();

        if (args.Length > 0 && args[0] == "-RegisterProcessAsComServer")
        {
            Log.Write("widget server started");
            int hr = CoRegisterClassObject(typeof(WidgetProvider).GUID,
                new WidgetProviderFactory<WidgetProvider>(),
                CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out uint cookie);
            Log.Write("CoRegisterClassObject hr=0x" + hr.ToString("X8"));
            Exit.WaitOne();
            CoRevokeClassObject(cookie);
            Log.Write("widget server exiting");
            return;
        }

        if (args.Length >= 3 && args[0] == "--selftest")
        {
            // For testing the ntfy client without the UI:
            // --selftest <outfile> <server> <topics> <count> [password <user> <secret> | token <secret>]
            var s = new Settings { ServerUrl = args[2], Topics = args[3], MessageCount = int.Parse(args[4]) };
            if (args.Length >= 8 && args[5] == "password") { s.Auth = AuthMode.Password; s.Username = args[6]; s.Secret = args[7]; }
            if (args.Length >= 7 && args[5] == "token") { s.Auth = AuthMode.Token; s.Secret = args[6]; }
            string output;
            try { output = JsonSerializer.Serialize(NtfyClient.FetchAsync(s).GetAwaiter().GetResult()); }
            catch (Exception ex) { output = "ERROR " + ex.Message; }
            File.WriteAllText(args[1], output);
            return;
        }

        if (args.Length >= 4 && args[0] == "--preview")
        {
            // For testing previews without the Widgets board: --preview <out.jpg> <url> <image|video>
            using var done = new ManualResetEventSlim();
            var uri = Media.Preview(args[2], args[3], Settings.Load(), () => done.Set());
            if (uri == null) { done.Wait(TimeSpan.FromSeconds(120)); uri = Media.Preview(args[2], args[3], Settings.Load(), () => { }); }
            if (uri != null) File.WriteAllBytes(args[1], Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]));
            else File.WriteAllText(args[1] + ".err", "no preview (see widget.log)");
            return;
        }

        // Windows Forms needs a single-threaded apartment.
        var ui = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            var form = new SettingsForm();
            if (args.Length >= 2 && args[0] == "--snapshot")
            {
                // For checking the layout: --snapshot <file.png> [none|password|token] [message]
                var mode = args.Length >= 3 && Enum.TryParse<AuthMode>(args[2], true, out var m) ? m : AuthMode.Password;
                form.ShowAuth(mode);
                if (args.Length >= 4) form.SetResult(args[3], args[3].StartsWith("✔"));
                form.Opacity = 0;
                form.Shown += (s, e) =>
                {
                    using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    form.Close();
                };
            }
            Application.Run(form);
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
    }
}

[ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IClassFactory
{
    [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
    [PreserveSig] int LockServer(bool fLock);
}

[ComVisible(true)]
class WidgetProviderFactory<T> : IClassFactory where T : IWidgetProvider, new()
{
    const int CLASS_E_NOAGGREGATION = -2147221232;
    const int E_NOINTERFACE = -2147467262;
    static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");

    public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
    {
        ppvObject = IntPtr.Zero;
        if (pUnkOuter != IntPtr.Zero) return CLASS_E_NOAGGREGATION;
        if (riid == typeof(T).GUID || riid == IID_IUnknown)
        {
            ppvObject = MarshalInspectable<IWidgetProvider>.FromManaged(new T());
            return 0;
        }
        return E_NOINTERFACE;
    }

    public int LockServer(bool fLock) => 0;
}
