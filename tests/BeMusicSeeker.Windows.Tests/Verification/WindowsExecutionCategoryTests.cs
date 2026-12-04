using System.Reflection;
using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.Tests;

/// <summary>Windows moduleを分割実行する分類カテゴリが、どのケースにも高々一つしか付かないことを確認します。</summary>
/// <remarks>分類カテゴリを付けないため、標準入口ではWindows.Remainingで実行されます。検査は属性の反射だけで、窓や資源を使いません。</remarks>
[TestClass]
public sealed class WindowsExecutionCategoryTests
{
    /// <summary>全テストメソッドが、クラス・メソッド・アセンブリの属性を合わせて分類カテゴリを高々一つしか持たないことを確認します。</summary>
    /// <remarks>
    /// 標準入口は分類カテゴリごとにこのアセンブリを別プロセスで実行し、Remainingは分類カテゴリすべての否定で選びます。
    /// クラスの移動時に元のカテゴリを置き換えず併記する誤りや、クラスとメソッドで別の分類カテゴリを持つ誤りは、同じケースの二重実行になるため検出します。
    /// </remarks>
    [TestMethod]
    public void EveryTestBelongsToAtMostOneWindowsClassificationCategory()
    {
        string[] classification = VerificationPlan.Create("verify", 12).Modules
            .Where(module => module.Name == "Windows" && module.ExecutionId != VerificationPlan.WindowsRemainingId)
            .Select(module => module.ExecutionId).ToArray();
        Assert.AreEqual(5, classification.Length, "分類カテゴリの数が契約と異なります。");

        Assembly assembly = typeof(WindowsExecutionCategoryTests).Assembly;
        string[] assemblyCategories = assembly.GetCustomAttributes<TestCategoryAttribute>().SelectMany(attribute => attribute.TestCategories).ToArray();
        var violations = new List<string>();
        foreach (Type type in assembly.GetTypes().Where(type => type.GetCustomAttribute<TestClassAttribute>(inherit: true) is not null))
        {
            string[] typeCategories = type.GetCustomAttributes<TestCategoryAttribute>(inherit: true).SelectMany(attribute => attribute.TestCategories).ToArray();
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(method => method.GetCustomAttribute<TestMethodAttribute>(inherit: true) is not null))
            {
                string[] methodCategories = method.GetCustomAttributes<TestCategoryAttribute>(inherit: true).SelectMany(attribute => attribute.TestCategories).ToArray();
                string[] named = assemblyCategories.Concat(typeCategories).Concat(methodCategories).Intersect(classification).ToArray();
                if (named.Length > 1) { violations.Add($"{type.FullName}.{method.Name}: {string.Join(", ", named)}"); }
            }
        }
        Assert.AreEqual(0, violations.Count, "分類カテゴリを二つ以上持つケースがあります。" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }
}
