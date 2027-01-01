using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group8GuardTests
{
    [Fact] public void CoreAssembly_NoAvaloniaOrAndroidReferences()
    {
        var refs = typeof(ListEngine).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "");
        Assert.DoesNotContain(refs, n => n.Contains("Avalonia") || n.Contains("Android"));
    }
    [Fact] public void SlotLease_StaleAsyncDiscarded()
    {
        var src = new SlotLeaseSource();
        var lease = src.Bind();
        Assert.True(lease.IsCurrent);
        src.Unbind(); // 回收
        Assert.False(lease.IsCurrent);
        var lease2 = src.Bind();
        Assert.True(lease2.IsCurrent); Assert.False(lease.IsCurrent);
    }
    [Fact] public void Prefetch_RespectsBudgetAndDirection()
    {
        var s = new PrefetchScheduler();
        var tasks = new List<PrefetchTask>
        {
            new("a", 0, 100, 3), new("b", 0, 200, 3), new("c", 0, -50, 1),
        };
        var plan = s.Plan(tasks, budgetMs: 6, direction: 1);
        Assert.Equal(2, plan.Count); // a+b 向下优先，预算内
        Assert.Equal("a", plan[0].Key.Value);
    }
}
