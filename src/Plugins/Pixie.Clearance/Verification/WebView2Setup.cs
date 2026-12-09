using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Pixie.Clearance.Verification;

/// <summary>
/// Points the WebView2 SDK at the <c>WebView2Loader.dll</c> this plugin carries (<c>runtimes\&lt;rid&gt;\native\</c>
/// next to its DLL). The plugin's load context resolves native DLLs from its deps.json too, but the SDK looks for the
/// loader on its own terms, and the app's folder doesn't have one — saying where it is removes the guesswork. The
/// SDK accepts this once, before anything else of it runs, hence the flag.
/// </summary>
internal static class WebView2Setup
{
    private static bool _done;

    public static void UseBundledLoader()
    {
        if (_done)
            return;
        _done = true;
        var rid = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "win-arm64",
            Architecture.X86 => "win-x86",
            _ => "win-x64",
        };
        var folder = Path.Combine(Path.GetDirectoryName(typeof(WebView2Setup).Assembly.Location)!, "runtimes", rid, "native");
        if (!File.Exists(Path.Combine(folder, "WebView2Loader.dll")))
            return;
        try
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(folder);
        }
        catch (InvalidOperationException)
        {
            // The loader is already loaded (from wherever the SDK found it first): nothing left to point at.
        }
    }
}
