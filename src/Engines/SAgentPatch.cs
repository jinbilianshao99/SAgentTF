namespace EAgentX.Engines
{
	/// <summary>
	/// 旧版 ChatGPT DOM 补丁已停用。M1.2 的 sagent_helper.js 统一负责输入、提交和回复节点识别，
	/// 避免旧补丁覆盖新版本的 replyState / userSent 实现。
	/// </summary>
	internal static class SAgentPatch
	{
		public const string Js = "(function(){ return 'ok'; })()";
	}
}
