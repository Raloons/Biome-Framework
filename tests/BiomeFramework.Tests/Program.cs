using System.Reflection;
using BiomeFramework.Tests;

var runner = new TestRunner();
// Every test class exposes static void Register(TestRunner). Reflection keeps parallel feature
// workstreams from having to edit this shared entry point.
foreach (var type in typeof(TestRunner).Assembly.GetTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
{
    var register = type.GetMethod("Register", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
        null, [typeof(TestRunner)], null);
    if (register is null || register.ReturnType != typeof(void)) continue;
    try
    {
        register.Invoke(null, [runner]);
    }
    catch (TargetInvocationException ex) when (ex.InnerException is not null)
    {
        throw ex.InnerException;
    }
}
int code = runner.Finish();
DrawingTests.Cleanup();
return code;
