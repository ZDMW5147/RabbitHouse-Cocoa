using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool SetForegroundWindow(IntPtr hwnd);
    [STAThread]static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);var previous=GetForegroundWindow();
        if (args.Contains("--material-fixture"))
        {
            int pipeArgument = Array.IndexOf(args, "--settings-fixture");
            using var settings = pipeArgument >= 0 ? new SettingsFixture(args[pipeArgument + 1]) : null;
            using var backdrop = new MaterialFixture();
            using var timeout = new System.Windows.Forms.Timer { Interval = 30000 };
            timeout.Tick += (_, _) => backdrop.Close();
            backdrop.Shown += (_, _) => timeout.Start();
            backdrop.FormClosed += (_, _) => SetForegroundWindow(previous);
            Application.Run(backdrop);
            return;
        }
        using var window=new Form{Text="Cocoa fullscreen verification",FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,Bounds=Screen.PrimaryScreen!.Bounds,TopMost=true,BackColor=Color.FromArgb(30,28,34),ShowInTaskbar=false};
        window.Controls.Add(new Label{Text="Rabbit House · 全屏隐藏验证",ForeColor=Color.White,AutoSize=true,Location=new Point(40,40),Font=new Font("Microsoft YaHei UI",18)});
        using var timer=new System.Windows.Forms.Timer{Interval=2400};timer.Tick+=(_,_)=>window.Close();window.Shown+=(_,_)=>{window.Activate();timer.Start();};window.FormClosed+=(_,_)=>SetForegroundWindow(previous);
        Application.Run(window);
    }

    private sealed class MaterialFixture : Form
    {
        public MaterialFixture()
        {
            Text = "Cocoa backdrop test pattern";
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.PrimaryScreen!.WorkingArea;
            ShowInTaskbar = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color[] colors = [Color.FromArgb(83, 58, 144), Color.FromArgb(198, 104, 155),
                Color.FromArgb(35, 124, 170), Color.FromArgb(28, 89, 91)];
            int stripe = ClientSize.Width / colors.Length;
            for (int i = 0; i < colors.Length; i++)
            {
                using var brush = new SolidBrush(colors[i]);
                e.Graphics.FillRectangle(brush, stripe * i, 0, stripe + 2, ClientSize.Height);
            }
            using var pattern = new SolidBrush(Color.FromArgb(142, 236, 197, 128));
            e.Graphics.FillEllipse(pattern, ClientSize.Width / 5, ClientSize.Height / 4,
                ClientSize.Width / 2, ClientSize.Height / 2);
        }
    }
}
