using System;
using System.Linq;
using System.Windows.Forms;

namespace TwEtf.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool smoke = args.Contains("--smoketest");
        int i = Array.IndexOf(args, "--root");
        string? root = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var form = new MainForm(smoke, root);
        Application.Run(form);
        return form.ExitCode;
    }
}
