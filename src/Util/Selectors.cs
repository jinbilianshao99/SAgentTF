using System;

namespace EAgentX.Util
{
	/// <summary>
	/// 网页版页面选择器。目标站点：ChatGPT（chatgpt.com / chat.openai.com）。
	/// ChatGPT 改版时只需在设置里改这几项，不用重新编译。
	/// </summary>
	public class Selectors
	{
		/// <summary>输入框（contenteditable 的 ProseMirror 编辑器，或 textarea）。</summary>
		public string Input { get; set; }

		/// <summary>发送按钮。</summary>
		public string Send { get; set; }

		/// <summary>助手回复节点（markdown 容器）。</summary>
		public string Reply { get; set; }

		/// <summary>生成中的标志（停止按钮等）。</summary>
		public string Generating { get; set; }

		/// <summary>登录页标志，用来判断是否还没登录。</summary>
		public string Login { get; set; }

		/// <summary>一轮对话的消息容器（用于统计轮次、判断是否已发出）。</summary>
		public string Msg { get; set; }

		/// <summary>助手消息主体容器（取 markdown 正文用）。</summary>
		public string Main { get; set; }

		public Selectors()
		{
			// ChatGPT：输入框是 #prompt-textarea 的 contenteditable div
			Input = "div#prompt-textarea, #prompt-textarea, div.ProseMirror[contenteditable='true'], textarea#prompt-textarea, textarea[placeholder], div[contenteditable='true']";
			// ChatGPT：发送按钮有稳定的 data-testid
			Send = "button[data-testid='send-button'], #composer-submit-button, button[aria-label*='Send'], button[aria-label*='发送'], button[type='submit']";
			// ChatGPT：优先按消息角色识别，markdown/prose 仅作为兼容回退
			Reply = "[data-message-author-role='assistant'], [data-chatgpt-assistant-response], main .markdown, main .prose, main [data-testid*='message-content']";
			// ChatGPT：生成中会出现停止按钮
			Generating = "button[data-testid='stop-button'], button[aria-label*='Stop'], button[aria-label*='停止'], [class*='stop-button']";
			// ChatGPT：未登录时是欢迎页 / 登录按钮
			Login = "button[data-testid='login-button'], a[href*='auth/login'], a[href*='auth0'], [data-testid='welcome']";
			// 一轮对话的容器
			Msg = "article[data-testid^='conversation-turn'], div[data-testid^='conversation-turn'], [data-message-author-role]";
			// 助手消息主体
			Main = "[data-message-author-role='assistant'] [data-testid*='message-content'], [data-message-author-role='assistant'] .markdown, [data-message-author-role='assistant'], .agent-turn";
		}

		public Selectors Clone()
		{
			Selectors copy = new Selectors();
			copy.Input = Input;
			copy.Send = Send;
			copy.Reply = Reply;
			copy.Generating = Generating;
			copy.Login = Login;
			copy.Msg = Msg;
			copy.Main = Main;
			return copy;
		}
	}
}

