using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using EAgentX.Util;

namespace EAgentX.Ui
{
	/// <summary>
	/// 顶部「关于」按钮打开的窗口：版本号、作者 GitHub、邮箱、用途与完整免责声明。
	/// 版本与联系方式全部取自 AppInfo，这里不写死任何字符串。
	/// </summary>
	public class AboutForm : Form
	{
		public AboutForm()
		{
			Text = "关于 " + AppInfo.Name;
			base.AutoScaleMode = AutoScaleMode.None;
			base.ClientSize = Ui.FitToScreen(620, 470, 0.80);
			base.FormBorderStyle = FormBorderStyle.FixedDialog;
			base.MaximizeBox = false;
			base.MinimizeBox = false;
			base.StartPosition = FormStartPosition.CenterParent;
			base.ShowInTaskbar = false;
			base.ShowIcon = false;
			Theme.StyleForm(this);
			base.DoubleBuffered = true;

			int padX = Ui.P(30);

			Label title = Theme.Label(AppInfo.TitleLine, UiFonts.DialogTitle, Theme.Text);
			title.Location = Ui.Pt(30, 24);
			base.Controls.Add(title);

			Label usage = Theme.Label("ChatGPT 桌面智能体 · 仅供技术学习与交流", Theme.UiFontSmall, Theme.Dim);
			usage.Location = Ui.Pt(32, 60);
			base.Controls.Add(usage);

			Label author = Theme.Label("作者 GitHub：" + AppInfo.Author + "（" + AppInfo.Homepage + "）", Theme.UiFont, Theme.Text);
			author.AutoSize = false;
			author.Size = Ui.Sz(560, 24);
			author.TextAlign = ContentAlignment.MiddleLeft;
			author.AutoEllipsis = true;
			author.Location = Ui.Pt(32, 92);
			base.Controls.Add(author);

			Label mail = Theme.Label("联系邮箱：" + AppInfo.Email, Theme.UiFont, Theme.Text);
			mail.AutoSize = false;
			mail.Size = Ui.Sz(560, 24);
			mail.TextAlign = ContentAlignment.MiddleLeft;
			mail.Location = Ui.Pt(32, 120);
			base.Controls.Add(mail);

			Label section = Theme.Label("用途与免责声明", UiFonts.H2, Theme.Text);
			section.Location = Ui.Pt(30, 158);
			base.Controls.Add(section);

			Label disclaimer = Theme.Label(AppInfo.Disclaimer, Theme.UiFontSmall, Theme.Dim);
			disclaimer.AutoSize = false;
			disclaimer.Size = Ui.Sz(560, 192);
			disclaimer.TextAlign = ContentAlignment.TopLeft;
			disclaimer.Location = Ui.Pt(padX, 192);
			base.Controls.Add(disclaimer);

			Button homeButton = new ModernButton
			{
				Text = "打开项目主页",
				Size = Ui.Sz(140, 38),
				Location = new Point(Ui.P(30), base.ClientSize.Height - Ui.P(24) - Ui.P(38))
			};
			Theme.StyleButton(homeButton, accent: false);
			homeButton.Click += delegate
			{
				OpenHomepage();
			};
			base.Controls.Add(homeButton);

			Button closeButton = new ModernButton
			{
				Text = "关闭",
				Size = Ui.Sz(104, 38),
				Location = new Point(base.ClientSize.Width - Ui.P(30) - Ui.P(104), base.ClientSize.Height - Ui.P(24) - Ui.P(38))
			};
			Theme.StyleButton(closeButton, accent: true);
			closeButton.DialogResult = DialogResult.OK;
			base.Controls.Add(closeButton);

			Tip.Attach(homeButton, AppInfo.Homepage);
			Tip.Attach(author, AppInfo.Homepage);
			Tip.Attach(mail, "复制后发邮件联系作者");

			base.AcceptButton = closeButton;
			base.CancelButton = closeButton;
		}

		private static void OpenHomepage()
		{
			try
			{
				Process.Start(new ProcessStartInfo(AppInfo.Homepage) { UseShellExecute = true });
			}
			catch
			{
				// 没有默认浏览器 / 被策略拦下时不要弹异常，用户照样能看到地址
			}
		}
	}
}
