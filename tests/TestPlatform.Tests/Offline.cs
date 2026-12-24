using System.Reflection;
using Xunit;

namespace TestPlatform;

public static class Offline
{
    public static async Task Main()
    {
        int count = 0;
        foreach (var type in new[] { typeof(EngineTests), typeof(FlowControlTests), typeof(TestStandPhase1Tests), typeof(TestStandPhase2Tests), typeof(TestStandPhase3Tests), typeof(ReportAndUiSpecTests), typeof(UpdateServiceTests) })
        {
            foreach (var method in type.GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() != null))
            {
                var rows = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(a => a.GetData(method)).ToList();
                if (rows.Count == 0) rows.Add([]);
                foreach (var data in rows)
                {
                    var instance = Activator.CreateInstance(type)!;
                    var result = method.Invoke(instance, data);
                    if (result is Task task) await task.WaitAsync(TimeSpan.FromSeconds(15));
                    Console.WriteLine($"PASS {type.Name}.{method.Name}");
                    count++;
                }
            }
        }
        if (count == 0) throw new InvalidOperationException();
        Console.WriteLine($"{count} offline checks passed.");
    }
}
