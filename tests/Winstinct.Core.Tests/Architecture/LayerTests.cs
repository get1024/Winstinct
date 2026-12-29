using System.Reflection;
using System.Runtime.InteropServices;

namespace Winstinct.Core.Tests.Architecture;

public sealed class LayerTests
{
    [Fact]
    public void CoreDoesNotReferenceDesktopOrRenderingLibraries()
    {
        var names = typeof(CoreJsonOptions).Assembly.GetReferencedAssemblies().Select(a => a.Name);
        Assert.DoesNotContain(names, n => n is "Winstinct" or "SkiaSharp" or "PresentationFramework"
            or "System.Windows.Forms" || n!.StartsWith("Avalonia", StringComparison.Ordinal));
    }

    [Fact]
    public void NativeDesktopCallsStayOutsideCore()
    {
        var imports = typeof(CoreJsonOptions).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Select(m => m.GetCustomAttribute<DllImportAttribute>()).OfType<DllImportAttribute>();
        // ScriptRomanization uses the system's Unicode transliterator.
        Assert.All(imports, import => Assert.Equal("icu.dll", import.Value, ignoreCase: true));
    }
}
