using System.Reflection;
using Grasshopper;
using Grasshopper.Kernel;

namespace Dragons.Shared;

internal static class GrasshopperParameterRegistration
{
    internal static GH_LoadingInstruction Load(Assembly parameterAssembly)
    {
        GH_ComponentServer server = Instances.ComponentServer;
        if (server.Libraries.Any(library => library.Assembly == parameterAssembly))
        {
            return GH_LoadingInstruction.Proceed;
        }

        // Rhino discovers .gha files in Yak packages. Ask Grasshopper to build
        // its native proxies for the public parameters in the companion DLL.
        MethodInfo parse = typeof(GH_ComponentServer).GetMethod(
            "ParseGHA", BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: new[] { typeof(Assembly), typeof(string) }, modifiers: null)
            ?? throw new MissingMethodException(typeof(GH_ComponentServer).FullName, "ParseGHA(Assembly, string)");
        if (parse.Invoke(server, new object[] { parameterAssembly, parameterAssembly.Location }) is not true)
        {
            throw new InvalidOperationException("Grasshopper could not register parameters from " + parameterAssembly.FullName);
        }
        return GH_LoadingInstruction.Proceed;
    }
}
