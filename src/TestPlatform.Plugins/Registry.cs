using System.Runtime.Loader;
using System.Reflection;
namespace TestPlatform;

public sealed class Registry : IModuleRegistry, IDisposable
{
    sealed class Scope(string path) : AssemblyLoadContext(isCollectible: true)
    {
        readonly AssemblyDependencyResolver resolver = new(path);
        protected override Assembly? Load(AssemblyName name)
        {
            var contract = typeof(IStepModule).Assembly;
            if (name.Name == contract.GetName().Name) return contract;
            return resolver.ResolveAssemblyToPath(name) is string dll ? LoadFromAssemblyPath(dll) : null;
        }
        protected override IntPtr LoadUnmanagedDll(string name) =>
            resolver.ResolveUnmanagedDllToPath(name) is string dll ? LoadUnmanagedDllFromPath(dll) : IntPtr.Zero;
    }
    readonly List<Scope> scopes = [];
    readonly Dictionary<string, IStepModule> modules = new();
    public IEnumerable<string> Keys => modules.Keys;
    public Registry()
    {
        foreach (var dir in Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "plugins")))
        {
            var path = Path.Combine(dir, Path.GetFileName(dir) + ".dll");
            var scope = new Scope(path);
            scopes.Add(scope);
            foreach (var type in scope.LoadFromAssemblyPath(path).GetExportedTypes()
                .Where(t => !t.IsAbstract && typeof(IStepModule).IsAssignableFrom(t)))
            {
                var module = (IStepModule)Activator.CreateInstance(type)!;
                modules.Add(module.ModuleKey, module);
            }
        }
    }
    public IStepModule Resolve(string key) => modules.TryGetValue(key, out var m) ? m : throw new InvalidDataException("未知模块 " + key);
    public void Dispose() { modules.Clear(); foreach (var s in scopes) s.Unload(); scopes.Clear(); }
}
