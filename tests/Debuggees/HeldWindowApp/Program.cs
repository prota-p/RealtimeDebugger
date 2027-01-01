namespace HeldWindowApp;

/// <summary>
/// A minimal WinForms debuggee with UI thread affinity. Redraws a counter and a color band every 100 ms, and
/// `--block-after <sec> --block-ms <ms>` stops the UI thread with Thread.Sleep (creates the same situation as held at an indefinite WaitPoint).
/// `--display <index>` selects the monitor to show it on (an index into `Screen.AllScreens`). The default is the center of the primary.
/// Writes the PID and HWND to stdout at startup (to check the `process` target of screenshots).
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var blockAfter = ReadInt(args, "--block-after", -1);
        var blockMs = ReadInt(args, "--block-ms", 30000);
        var display = ReadInt(args, "--display", -1);

        // ApplicationConfiguration.Initialize() is an SDK-generated type, invisible to the semantic analysis of the instrumentation (Transformation), so call these directly
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var form = new Form { Text = "HeldWindowApp", ClientSize = new Size(960, 540), StartPosition = FormStartPosition.CenterScreen };
        PlaceOnDisplay(form, display);
        var label = new Label { Dock = DockStyle.Top, Height = 80, Font = new Font("Segoe UI", 28), TextAlign = ContentAlignment.MiddleCenter };
        var band = new Panel { Dock = DockStyle.Fill, BackColor = Color.SteelBlue };
        form.Controls.Add(band);
        form.Controls.Add(label);

        var tick = 0;
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            tick++;
            var color = NextBandColor(tick);
            label.Text = $"tick {tick}  {DateTime.Now:HH:mm:ss.fff}";
            band.BackColor = color;
            if (blockAfter >= 0 && tick == blockAfter * 10)
            {
                BlockUiThread(label, blockMs, tick);
            }
        };
        form.Shown += (_, _) =>
        {
            Console.WriteLine($"PID={Environment.ProcessId} HWND=0x{form.Handle.ToInt64():X8}");
            timer.Start();
        };
        Application.Run(form);
    }

    private static void PlaceOnDisplay(Form form, int display)
    {
        if (display < 0 || display >= Screen.AllScreens.Length)
        {
            return;
        }

        var area = Screen.AllScreens[display].WorkingArea;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(area.X + ((area.Width - form.Width) / 2), area.Y + ((area.Height - form.Height) / 2));
    }

    private static Color NextBandColor(int tick)
    {
        var red = 40 + tick * 7 % 200;
        return Color.FromArgb(red, 90, 160);
    }

    private static void BlockUiThread(Label label, int blockMs, int tick)
    {
        label.Text = $"BLOCKING UI thread for {blockMs} ms (tick {tick})";
        label.Refresh();
        Console.WriteLine($"BlockStarted:{blockMs} at {DateTime.Now:HH:mm:ss.fff}");
        Thread.Sleep(blockMs);
        Console.WriteLine($"BlockCompleted at {DateTime.Now:HH:mm:ss.fff}");
    }

    private static int ReadInt(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : fallback;
    }
}
