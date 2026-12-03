using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

internal static class Harness
{
	private static Assembly Asm;
	private static TextWriter W;
	private static string AppPath;
	private static int Passed;
	private static int Failed;

	private static int Main(string[] argv)
	{
		if (argv.Length < 2)
		{
			Console.Error.WriteLine("usage: Harness.exe <EAgentX-tf.exe> <report.txt>");
			return 2;
		}
		AppPath = argv[0];
		W = new StreamWriter(argv[1], false, new UTF8Encoding(false));
		try
		{
			Asm = Assembly.LoadFrom(AppPath);
			Section("环境");
			Line("程序集: " + Asm.Location);
			Line("版本: " + Asm.GetName().Version);
			Line("运行时: " + Environment.Version);

			Section("1. 人设加载");
			TestPersonaLoad();
			Section("2. 人设分布（200 次新会话抽取）");
			TestPersonaDistribution();
			Section("3. 会话内稳定性（50 次重读）");
			TestSessionStability();
			Section("4. 人设内容完整性 / 协议未被破坏");
			TestPersonaIntegrity();
			Section("5. 并发安全（8 线程 × 200 次）");
			TestConcurrency();
			Section("6. 间隔分布（5000 采样，2–7 秒）");
			TestIntervalDistribution();
			Section("7. 间隔边界与收敛");
			TestIntervalEdges();
			Section("8. 间隔是否真的用于等待（调用点核对）");
			TestIntervalWiring();
		}
		catch (Exception ex)
		{
			Fail("harness 异常: " + ex);
		}
		finally
		{
			Section("结果");
			Line(string.Format(CultureInfo.InvariantCulture, "通过 {0} 项，失败 {1} 项", Passed, Failed));
			W.Flush();
			W.Close();
			Console.WriteLine("PASS=" + Passed + " FAIL=" + Failed);
		}
		return Failed == 0 ? 0 : 1;
	}

	// ---------------- helpers ----------------
	private static void Section(string t) { W.WriteLine(); W.WriteLine("## " + t); }
	private static void Line(string t) { W.WriteLine("   " + t); }
	private static void Ok(string t) { Passed++; W.WriteLine("[PASS] " + t); }
	private static void Fail(string t) { Failed++; W.WriteLine("[FAIL] " + t); }
	private static void Check(bool cond, string name, string detail)
	{
		if (cond) { Ok(name); }
		else { Fail(name + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail)); }
	}

	private static Type T(string full) { return Asm.GetType(full, true); }

	private static object NewSettings()
	{
		return Activator.CreateInstance(T("EAgentX.Util.Settings"));
	}

	private static void SetSetting(object settings, string prop, int value)
	{
		T("EAgentX.Util.Settings").GetProperty(prop).SetValue(settings, value, null);
	}

	private static string[] LoadPersonas()
	{
		MethodInfo m = T("EAgentX.Core.PromptBuilder").GetMethod("LoadPersonas", BindingFlags.NonPublic | BindingFlags.Static);
		return (string[])m.Invoke(null, null);
	}

	private static void PickPersona()
	{
		T("EAgentX.Core.PromptBuilder").GetMethod("PickPersonaForSession", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
	}

	private static string CurrentPersona()
	{
		MethodInfo m = T("EAgentX.Core.PromptBuilder").GetMethod("CurrentPersona", BindingFlags.NonPublic | BindingFlags.Static);
		return (string)m.Invoke(null, null);
	}

	private static string BuiltIn(object settings)
	{
		MethodInfo m = T("EAgentX.Core.PromptBuilder").GetMethod("BuiltIn", BindingFlags.Public | BindingFlags.Static);
		return (string)m.Invoke(null, new object[] { settings });
	}

	private static string FirstTask(object settings, string task)
	{
		MethodInfo m = T("EAgentX.Core.PromptBuilder").GetMethod("FirstTask", BindingFlags.Public | BindingFlags.Static);
		return (string)m.Invoke(null, new object[] { settings, task });
	}

	private static int NextIntervalMs(int min, int max)
	{
		Type t = T("EAgentX.Core.AgentSession");
		object session = FormatterServices.GetUninitializedObject(t);
		object settings = NewSettings();
		SetSetting(settings, "SendIntervalSec", min);
		SetSetting(settings, "SendIntervalMaxSec", max);
		FieldInfo f = t.GetField("S", BindingFlags.NonPublic | BindingFlags.Instance);
		if (f == null) { throw new InvalidOperationException("找不到 AgentSession.S 字段"); }
		f.SetValue(session, settings);
		MethodInfo m = t.GetMethod("NextIntervalMs", BindingFlags.NonPublic | BindingFlags.Instance);
		return (int)m.Invoke(session, null);
	}

	private static double ChiSquare(int[] counts, int total)
	{
		double expected = (double)total / counts.Length;
		double chi = 0;
		for (int i = 0; i < counts.Length; i++)
		{
			double d = counts[i] - expected;
			chi += d * d / expected;
		}
		return chi;
	}

	// ---------------- tests ----------------
	private static void TestPersonaLoad()
	{
		string[] p = LoadPersonas();
		Check(p.Length == 10, "加载到 10 套人设", "实际 " + p.Length);
		HashSet<string> uniq = new HashSet<string>();
		int minLen = int.MaxValue, maxLen = 0;
		for (int i = 0; i < p.Length; i++)
		{
			uniq.Add(p[i]);
			minLen = Math.Min(minLen, p[i].Length);
			maxLen = Math.Max(maxLen, p[i].Length);
			Check(p[i].Trim().Length > 20, "变体 " + (i + 1) + " 非空且像人话", "长度 " + p[i].Length);
		}
		Check(uniq.Count == 10, "10 套互不相同", "去重后 " + uniq.Count);
		Line("长度区间: " + minLen + " – " + maxLen + " 字符");
	}

	private static void TestPersonaDistribution()
	{
		int n = 200;
		Dictionary<string, int> hit = new Dictionary<string, int>();
		string[] order = new string[0];
		string prev = null;
		int repeat = 0;
		for (int i = 0; i < n; i++)
		{
			PickPersona();
			string cur = CurrentPersona();
			if (cur == prev) { repeat++; }
			prev = cur;
			if (!hit.ContainsKey(cur)) { hit[cur] = 0; }
			hit[cur] = hit[cur] + 1;
		}
		int[] counts = new int[hit.Count];
		hit.Values.CopyTo(counts, 0);
		Array.Sort(counts);
		Line("抽到不同人设: " + hit.Count + " / 10");
		StringBuilder sb = new StringBuilder();
		for (int i = 0; i < counts.Length; i++)
		{
			if (i > 0) { sb.Append(", "); }
			sb.Append(counts[i]);
		}
		Line("每套命中次数(升序): " + sb.ToString());
		Check(hit.Count == 10, "10 套全部可被抽到", "只抽到 " + hit.Count);
		double chi = ChiSquare(counts, n);
		Line(string.Format(CultureInfo.InvariantCulture, "卡方统计量 = {0:F2}（df=9，p<0.001 临界值 27.88）", chi));
		Check(chi < 27.88, "分布均匀（未拒绝均匀假设）", "chi2=" + chi.ToString("F2", CultureInfo.InvariantCulture));
		Line("相邻两次重复率: " + repeat + " / " + (n - 1) + "（理论 ≈ 1/10）");
		Check(repeat <= 40, "没有出现成串重复（说明种子不退化）", "重复 " + repeat);
	}

	private static void TestSessionStability()
	{
		PickPersona();
		string first = CurrentPersona();
		bool stable = true;
		for (int i = 0; i < 50; i++)
		{
			if (CurrentPersona() != first) { stable = false; }
		}
		Check(stable, "同一会话内 50 次读取恒定", "");
		object settings = NewSettings();
		string a = BuiltIn(settings);
		string b = BuiltIn(settings);
		Check(a == b, "同一会话内构建的完整提示词逐字相同", "");
		Check(a.StartsWith(first), "人设位于提示词开头", "");
	}

	private static void TestPersonaIntegrity()
	{
		string[] p = LoadPersonas();
		object settings = NewSettings();
		for (int i = 0; i < p.Length; i++)
		{
			string v = p[i];
			Check(v.IndexOf("{{", StringComparison.Ordinal) < 0, "变体 " + (i + 1) + " 不含未替换占位符", "");
			Check(v.IndexOf("===== PERSONA =====", StringComparison.Ordinal) < 0, "变体 " + (i + 1) + " 未被分隔符污染", "");
			Check(v.IndexOf("powershell_tool", StringComparison.Ordinal) < 0, "变体 " + (i + 1) + " 不自带工具协议", "");
		}
		// 逐套强制生效后检查完整提示词
		int bad = 0;
		for (int i = 0; i < p.Length; i++)
		{
			ForcePersonaIndex(i);
			string full = BuiltIn(settings);
			if (!full.StartsWith(p[i])) { bad++; Line("变体 " + (i + 1) + " 未成为提示词开头"); }
			if (full.IndexOf("{{PERSONA}}", StringComparison.Ordinal) >= 0) { bad++; Line("变体 " + (i + 1) + " 占位符未替换"); }
			if (full.IndexOf("powershell_tool", StringComparison.Ordinal) < 0) { bad++; Line("变体 " + (i + 1) + " 丢了 powershell_tool"); }
			if (full.IndexOf("tf_write", StringComparison.Ordinal) < 0) { bad++; Line("变体 " + (i + 1) + " 丢了 tf_write"); }
			string firstTask = FirstTask(settings, "检查协议");
			if (firstTask.IndexOf("[TASK_DONE]", StringComparison.Ordinal) < 0) { bad++; Line("变体 " + (i + 1) + " 丢了首轮完成标记"); }
			if (CountOf(firstTask, p[i]) != 1) { bad++; Line("变体 " + (i + 1) + " 在首轮消息里出现 " + CountOf(firstTask, p[i]) + " 次（应为 1）"); }
			if (firstTask.IndexOf("检查协议", StringComparison.Ordinal) < 0) { bad++; Line("变体 " + (i + 1) + " 首轮消息丢了用户任务"); }
			if (full.IndexOf("{{WORKDIR}}", StringComparison.Ordinal) >= 0) { bad++; Line("变体 " + (i + 1) + " 有未替换占位符"); }
		}
		Check(bad == 0, "10 套人设逐一注入后协议与占位符都正确", "问题 " + bad + " 处");
	}

	private static int CountOf(string haystack, string needle)
	{
		if (string.IsNullOrEmpty(needle)) { return 0; }
		int n = 0, at = 0;
		while ((at = haystack.IndexOf(needle, at, StringComparison.Ordinal)) >= 0) { n++; at += needle.Length; }
		return n;
	}

	private static void ForcePersonaIndex(int idx)
	{
		Type t = T("EAgentX.Core.PromptBuilder");
		FieldInfo f = t.GetField("PersonaIndex", BindingFlags.NonPublic | BindingFlags.Static);
		f.SetValue(null, idx);
	}

	private static void TestConcurrency()
	{
		Exception boom = null;
		Thread[] th = new Thread[8];
		for (int i = 0; i < th.Length; i++)
		{
			th[i] = new Thread(delegate()
			{
				try
				{
					object settings = NewSettings();
					for (int k = 0; k < 200; k++)
					{
						PickPersona();
						string v = CurrentPersona();
						if (string.IsNullOrEmpty(v)) { throw new InvalidOperationException("空人设"); }
						string full = BuiltIn(settings);
						if (full.IndexOf("{{PERSONA}}", StringComparison.Ordinal) >= 0) { throw new InvalidOperationException("占位符未替换"); }
					}
				}
				catch (Exception ex) { boom = ex; }
			});
			th[i].IsBackground = true;
			th[i].Start();
		}
		for (int i = 0; i < th.Length; i++) { th[i].Join(60000); }
		Check(boom == null, "8 线程并发抽取/构建无异常", boom == null ? "" : boom.Message);
	}

	private static void TestIntervalDistribution()
	{
		int n = 5000;
		int[] samples = new int[n];
		for (int i = 0; i < n; i++) { samples[i] = NextIntervalMs(2, 7); }
		int min = int.MaxValue, max = int.MinValue;
		long sum = 0;
		HashSet<int> distinct = new HashSet<int>();
		for (int i = 0; i < n; i++)
		{
			min = Math.Min(min, samples[i]);
			max = Math.Max(max, samples[i]);
			sum += samples[i];
			distinct.Add(samples[i]);
		}
		double mean = (double)sum / n;
		double var = 0;
		for (int i = 0; i < n; i++) { double d = samples[i] - mean; var += d * d; }
		double sd = Math.Sqrt(var / n);
		Line(string.Format(CultureInfo.InvariantCulture, "最小 {0} ms / 最大 {1} ms / 均值 {2:F1} ms / 标准差 {3:F1} ms", min, max, mean, sd));
		Line("不同取值个数: " + distinct.Count + " / " + n + "（区间宽度 5000 ms）");
		Check(min >= 2000, "下界不小于 2 秒", "min=" + min);
		Check(max < 7000, "上界严格小于 7 秒", "max=" + max);
		// 5000 次从 5000 个毫秒槽取值，按生日模型期望去重后约 3160 个；偏离过多才说明取值被量化到少数固定值
		double expectedDistinct = 5000.0 * (1.0 - Math.Exp(-1.0));
		Check(Math.Abs(distinct.Count - expectedDistinct) < 200, "取值数符合连续均匀模型（不是几个固定值）", "distinct=" + distinct.Count + " 期望≈" + expectedDistinct.ToString("F0", CultureInfo.InvariantCulture));
		Check(mean > 4400 && mean < 4600, "均值接近区间中点 4500 ms", "mean=" + mean.ToString("F1", CultureInfo.InvariantCulture));
		Check(sd > 1350 && sd < 1500, "标准差接近均匀分布理论值 1443 ms", "sd=" + sd.ToString("F1", CultureInfo.InvariantCulture));

		// 50 个 100ms 桶的卡方检验
		int[] bins = new int[50];
		for (int i = 0; i < n; i++)
		{
			int b = (samples[i] - 2000) / 100;
			if (b < 0) { b = 0; }
			if (b > 49) { b = 49; }
			bins[b]++;
		}
		double chi = ChiSquare(bins, n);
		int emptyBins = 0;
		for (int i = 0; i < bins.Length; i++) { if (bins[i] == 0) { emptyBins++; } }
		Line(string.Format(CultureInfo.InvariantCulture, "50 个 100ms 桶卡方 = {0:F2}（df=49，p<0.001 临界 87.0）", chi));
		Line("空桶个数: " + emptyBins);
		Check(emptyBins == 0, "每个 100ms 桶都被命中（全区间覆盖）", "空桶 " + emptyBins);
		Check(chi < 87.0, "分布均匀（未拒绝均匀假设）", "chi2=" + chi.ToString("F2", CultureInfo.InvariantCulture));

		// 滞后 1 自相关：相邻两次不应相关（排除"每次 +1"这类伪随机）
		double num = 0, den = 0;
		for (int i = 1; i < n; i++) { num += (samples[i] - mean) * (samples[i - 1] - mean); }
		for (int i = 0; i < n; i++) { double d = samples[i] - mean; den += d * d; }
		double r = num / den;
		Line(string.Format(CultureInfo.InvariantCulture, "滞后 1 自相关 r = {0:F4}", r));
		Check(Math.Abs(r) < 0.05, "相邻采样互不相关（无序列相关）", "r=" + r.ToString("F4", CultureInfo.InvariantCulture));

		// 前半 vs 后半：确认没有"越跑越大"或"卡在某个值"
		double firstHalf = 0, secondHalf = 0;
		int half = n / 2;
		for (int i = 0; i < half; i++) { firstHalf += samples[i]; }
		for (int i = half; i < n; i++) { secondHalf += samples[i]; }
		firstHalf /= half; secondHalf /= (n - half);
		Line(string.Format(CultureInfo.InvariantCulture, "前半均值 {0:F1} / 后半均值 {1:F1}", firstHalf, secondHalf));
		Check(Math.Abs(firstHalf - secondHalf) < 100, "前后半段均值一致（无漂移）", Math.Abs(firstHalf - secondHalf).ToString("F1", CultureInfo.InvariantCulture));
	}

	private static void TestIntervalEdges()
	{
		// 下限=上限：恒定值
		bool allEqual = true;
		int v0 = NextIntervalMs(3, 3);
		for (int i = 0; i < 200; i++) { if (NextIntervalMs(3, 3) != v0) { allEqual = false; } }
		Check(allEqual && v0 == 3000, "下限=上限 时固定 3000 ms", "v0=" + v0);

		// 关闭间隔
		bool allZero = true;
		for (int i = 0; i < 100; i++) { if (NextIntervalMs(0, 0) != 0) { allZero = false; } }
		Check(allZero, "下限 0 时返回 0（不等待）", "");

		// 上限小于下限：按秒换算后仍落在 [min,max]
		bool inRange = true;
		int lo = int.MaxValue, hi = int.MinValue;
		for (int i = 0; i < 2000; i++)
		{
			int v = NextIntervalMs(4, 5);
			lo = Math.Min(lo, v); hi = Math.Max(hi, v);
			if (v < 4000 || v >= 5000) { inRange = false; }
		}
		Check(inRange, "1 秒宽的区间 [4000,5000) 全部命中", "lo=" + lo + " hi=" + hi);
		Check(hi - lo > 900, "1 秒宽区间也被铺满（毫秒级抖动）", "跨度 " + (hi - lo));

		// Settings.Normalize 收敛
		object s = NewSettings();
		SetSetting(s, "SendIntervalSec", 5);
		SetSetting(s, "SendIntervalMaxSec", 2);
		T("EAgentX.Util.Settings").GetMethod("Normalize").Invoke(s, null);
		int fixedMax = (int)T("EAgentX.Util.Settings").GetProperty("SendIntervalMaxSec").GetValue(s, null);
		Check(fixedMax == 5, "上限<下限 时 Normalize 抬到下限", "max=" + fixedMax);
	}

	private static void TestIntervalWiring()
	{
		Type t = T("EAgentX.Core.AgentSession");
		MethodInfo m = t.GetMethod("NextIntervalMs", BindingFlags.NonPublic | BindingFlags.Instance);
		Check(m != null, "NextIntervalMs 存在于 AgentSession", "");
		// 用 IL 字节里的调用点数量确认每轮都取一次新值（不在构造时算一次）
		List<MethodInfo> all = new List<MethodInfo>();
		CollectMethods(t, all);
		MethodInfo[] methods = all.ToArray();
		int callers = 0;
		for (int i = 0; i < methods.Length; i++)
		{
			byte[] il = methods[i].GetMethodBody() == null ? null : methods[i].GetMethodBody().GetILAsByteArray();
			if (il == null) { continue; }
			for (int k = 0; k + 4 < il.Length; k++)
			{
				if (il[k] == 0x28 || il[k] == 0x6F)
				{
					int token = BitConverter.ToInt32(il, k + 1);
					try
					{
						MethodBase target = methods[i].Module.ResolveMethod(token);
						if (target != null && target.Name == "NextIntervalMs") { callers++; Line("调用点: " + methods[i].Name); }
					}
					catch { }
				}
			}
		}
		Check(callers >= 1, "NextIntervalMs 有真实调用点（不是死代码）", "调用点 " + callers);
	}

	/// <summary>含 async 状态机在内的所有方法（NextIntervalMs 的调用点就在状态机 MoveNext 里）。</summary>
	private static void CollectMethods(Type t, List<MethodInfo> sink)
	{
		MethodInfo[] own = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
		for (int i = 0; i < own.Length; i++) { sink.Add(own[i]); }
		Type[] nested = t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);
		for (int i = 0; i < nested.Length; i++) { CollectMethods(nested[i], sink); }
	}
}
