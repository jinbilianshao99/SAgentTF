using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

internal static class Shoot
{
	private static Assembly Asm;

	/// <summary>
	/// usage: Shoot.exe <app.exe> <out.png> <light|dark> <main|about>
	/// 直接反射构造窗体后 DrawToBitmap，不需要真实桌面，也不会和正在运行的实例抢单实例互斥量。
	/// </summary>
	[STAThread]
	private static int Main(string[] argv)
	{
		if (argv.Length < 4)
		{
			Console.Error.WriteLine("usage: Shoot.exe <app.exe> <out.png> <light|dark> <main|about>");
			return 2;
		}
		string appExe = argv[0];
		string outPath = argv[1];
		string theme = argv[2];
		string mode = argv[3];

		WriteTheme(theme);
		Asm = Assembly.LoadFrom(appExe);
		Application.EnableVisualStyles();
		Asm.GetType("EAgentX.Ui.Theme", true).GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

		if (mode == "check-about")
		{
			return CheckAboutButton();
		}

		string typeName = (mode == "about") ? "EAgentX.Ui.AboutForm" : "EAgentX.Ui.MainForm";
		Type formType = Asm.GetType(typeName, true);
		using (Form form = (Form)Activator.CreateInstance(formType))
		{
			form.Show();
			Pump(1200);
			int w = Save(form, outPath);
			form.Close();
			return (w > 0) ? 0 : 1;
		}
	}

	/// <summary>功能验证：主窗口的「关于」按钮必须真的弹出关于窗口（截图是直接构造窗体，测不到这条线）。</summary>
	private static int CheckAboutButton()
	{
		Type formType = Asm.GetType("EAgentX.Ui.MainForm", true);
		using (Form shell = (Form)Activator.CreateInstance(formType))
		{
			shell.Show();
			Pump(1200);
			Button btn = FindButton(shell, "关于");
			if (btn == null)
			{
				Console.Error.WriteLine("FAIL 找不到关于按钮");
				return 1;
			}
			int ticks = 0;
			Form seen = null;
			System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
			timer.Interval = 400;
			timer.Tick += delegate(object sender, EventArgs e)
			{
				ticks++;
				if (ticks == 1) { btn.PerformClick(); return; }
				seen = FindForm(shell, "关于");
				if (seen != null)
				{
					Console.WriteLine("OK 关于按钮弹出了: " + seen.Text + " (" + seen.Width + "x" + seen.Height + ")");
					timer.Stop();
					string txt = Describe(seen);
					Console.WriteLine(txt);
					Environment.Exit(0);
				}
				if (ticks > 25)
				{
					Console.Error.WriteLine("FAIL 点了关于按钮但没弹出窗口");
					Environment.Exit(1);
				}
			};
			timer.Start();
			Application.Run();
			return 1;
		}
	}

	private static Button FindButton(Control root, string text)
	{
		for (int i = 0; i < root.Controls.Count; i++)
		{
			Control c = root.Controls[i];
			Button b = c as Button;
			if (b != null && b.Text == text) { return b; }
			Button nested = FindButton(c, text);
			if (nested != null) { return nested; }
		}
		return null;
	}

	private static string Describe(Form form)
	{
		string all = "";
		foreach (Control c in form.Controls)
		{
			Label l = c as Label;
			if (l != null) { all += l.Text + " | "; }
		}
		bool hasEmail = all.Contains("2013182991@qq.com");
		bool hasVersion = all.Contains("v" + Asm.GetName().Version.ToString(3));
		bool hasDisclaimer = all.Contains("不承担");
		return "EMAIL=" + hasEmail + " VERSION=" + hasVersion + " DISCLAIMER=" + hasDisclaimer;
	}

	private static Form FindForm(Form main, string like)
	{
		FormCollection forms = Application.OpenForms;
		for (int i = 0; i < forms.Count; i++)
		{
			Form f = forms[i];
			if (f != main && f.Text != null && f.Text.Contains(like)) { return f; }
		}
		return null;
	}

	private static void Pump(int ms)
	{
		DateTime end = DateTime.Now.AddMilliseconds(ms);
		while (DateTime.Now < end)
		{
			Application.DoEvents();
			System.Threading.Thread.Sleep(20);
		}
	}

	private static int Save(Form form, string path)
	{
		try
		{
			int w = form.Width;
			int h = form.Height;
			using (Bitmap bmp = new Bitmap(w, h))
			{
				form.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) { Directory.CreateDirectory(dir); }
				bmp.Save(path, ImageFormat.Png);
			}
			Console.WriteLine("saved " + path + " (" + w + "x" + h + ")");
			return w;
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("截图失败 " + path + ": " + ex.Message);
			return 0;
		}
	}

	private static void WriteTheme(string mode)
	{
		try
		{
			string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EAgentX-tf");
			Directory.CreateDirectory(dir);
			string body = "{\"version\": 1, \"mode\": \"" + (mode == "dark" ? "dark" : "light") + "\"}";
			File.WriteAllText(Path.Combine(dir, "theme.json"), body, new UTF8Encoding(false));
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("写主题失败: " + ex.Message);
		}
	}
}
