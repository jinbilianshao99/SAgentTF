using System;
using System.Reflection;

namespace EAgentX.Util
{
	/// <summary>
	/// 版本号 / 作者 / 联系方式的唯一出口。
	/// 版本号只在 AssemblyInfo.cs 里改一处，界面、关于窗口、启动横幅、自检全部从这里读，
	/// 避免出现「exe 属性里是旧版本、界面上又是另一个版本」的情况。
	/// </summary>
	public static class AppInfo
	{
		public const string Name = "SAgentTF";

		/// <summary>作者 GitHub 用户名。</summary>
		public const string Author = "jinbilianshao99";

		/// <summary>作者联系邮箱。</summary>
		public const string Email = "2013182991@qq.com";

		/// <summary>项目主页。</summary>
		public const string Homepage = "https://github.com/jinbilianshao99/SAgentTF";

		private static string CachedVersion;

		/// <summary>形如 1.0.11：取 AssemblyVersion 后去掉末尾的 .0 修订位。</summary>
		public static string Version
		{
			get
			{
				if (CachedVersion != null)
				{
					return CachedVersion;
				}
				string full = VersionFull;
				int cut = full.LastIndexOf('.');
				if (cut > 0 && full.Substring(cut + 1) == "0")
				{
					CachedVersion = full.Substring(0, cut);
				}
				else
				{
					CachedVersion = full;
				}
				return CachedVersion;
			}
		}

		/// <summary>形如 1.0.11.0，用于跟 exe 文件属性逐位对照。</summary>
		public static string VersionFull
		{
			get
			{
				try
				{
					Version v = Assembly.GetExecutingAssembly().GetName().Version;
					return (v == null) ? "0.0.0.0" : v.ToString();
				}
				catch
				{
					return "0.0.0.0";
				}
			}
		}

		/// <summary>标题栏用：「SAgentTF v1.0.11」。</summary>
		public static string TitleLine
		{
			get { return Name + " v" + Version; }
		}

		/// <summary>状态栏用：版本 + 作者 + 邮箱 + 一句话免责。</summary>
		public static string ShortLine
		{
			get
			{
				return "v" + Version + "    ·    作者 GitHub " + Author + "    ·    " + Email + "    ·    仅供技术学习与交流，使用风险自负";
			}
		}

		/// <summary>关于窗口里的完整免责声明。</summary>
		public const string Disclaimer =
			"本软件仅供技术学习与交流使用，请勿用于任何商业用途，或用于违反目标平台服务条款的用途。\r\n" +
			"\r\n" +
			"本软件通过浏览器自动化（Chrome DevTools Protocol）操作 ChatGPT 网页版，这种方式可能与平台的服务条款存在冲突。" +
			"使用者应自行评估并承担全部风险，包括但不限于：账号被限流、被警告、被封禁或永久停用，以及由此产生的数据丢失、订阅损失等后果。\r\n" +
			"\r\n" +
			"因使用本软件而产生的任何直接或间接损失与责任，均由使用者自行承担；本软件作者不承担任何形式的责任，也不作任何明示或暗示的担保。" +
			"本软件按「现状」提供，不保证功能正确、不保证长期可用、不保证不被平台检测。\r\n" +
			"\r\n" +
			"请在使用前确认你的行为符合所在地区的法律法规以及目标平台的服务条款。若不同意上述条款，请立即停止使用并删除本软件。";
	}
}
