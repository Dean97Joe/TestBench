using System.Reflection;
using Xunit;

namespace TestPlatform;

public static class Offline
{
    public static async Task Main()
    {
        int count=0;
        foreach(var method in typeof(EngineTests).GetMethods().Where(m=>m.GetCustomAttribute<FactAttribute>()!=null))
        {
            var rows=method.GetCustomAttributes<InlineDataAttribute>().SelectMany(a=>a.GetData(method)).ToList();
            if(rows.Count==0)rows.Add([]);
            foreach(var data in rows)
            {
                var result=method.Invoke(new EngineTests(),data);
                if(result is Task task)await task.WaitAsync(TimeSpan.FromSeconds(15));
                Console.WriteLine("PASS "+method.Name);
                count++;
            }
        }
        if(count==0)throw new InvalidOperationException();
        Console.WriteLine($"{count} offline checks passed.");
    }
}

