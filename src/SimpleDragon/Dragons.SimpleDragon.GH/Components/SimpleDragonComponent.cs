using GH_IO.Serialization;
using Dragons.BuildingEnergy.Contracts;
using Grasshopper.Kernel;

namespace Dragons.SimpleDragon.Grasshopper.Components;

internal static class SimpleDragonPanels
{
    internal const string Category = "SimpleDragon";
    internal const string Construction = "Construction";
    internal const string Geometry = "Geometry";
    internal const string Model = "Model";
    internal const string Simulation = "Simulation";
    internal const string Analysis = "Analysis";
}

public abstract class SimpleDragonComponent : GH_Component
{
    protected SimpleDragonComponent(
        string name,
        string nickname,
        string description,
        string subcategory)
        : base(name, nickname, description, SimpleDragonPanels.Category, subcategory)
    {
    }

    protected override Bitmap? Icon => PluginIcons.ForComponent(GetType());

    protected virtual int? FirstAppendedInputIndex => null;

    public override bool Read(GH_IReader reader)
    {
        // Earlier definitions store only the original inputs. Supply the new port's
        // registered default while letting Grasshopper restore every existing wire.
        if (FirstAppendedInputIndex is int first && reader is GH_IWriter writer
            && reader.ChunkExists("param_input", first - 1))
        {
            int missing = Params.Input.Count;
            while (missing > first && !reader.ChunkExists("param_input", missing - 1))
            {
                missing--;
            }

            for (int index = missing; index < Params.Input.Count; index++)
            {
                Params.Input[index].Write(writer.CreateChunk("param_input", index));
            }
        }

        return base.Read(reader);
    }

    protected sealed override void SolveInstance(IGH_DataAccess DA)
    {
        try
        {
            Solve(DA);
        }
        catch (Exception exception)
        {
            AddRuntimeMessage(
                GH_RuntimeMessageLevel.Error,
                exception.GetType().Name + ": " + exception.Message);
        }
    }

    protected abstract void Solve(IGH_DataAccess DA);

    protected string ResolveDocumentPath(string path)
    {
        return GrasshopperDocumentPathResolver.Resolve(path, OnPingDocument());
    }

    protected string ResolveDocumentPath(string path, string unsavedDocumentDirectory)
    {
        return GrasshopperDocumentPathResolver.Resolve(
            path,
            OnPingDocument(),
            unsavedDocumentDirectory);
    }

    protected void Report(IEnumerable<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            GH_RuntimeMessageLevel level = diagnostic.Severity switch
            {
                DiagnosticSeverity.Info => GH_RuntimeMessageLevel.Remark,
                DiagnosticSeverity.Warning => GH_RuntimeMessageLevel.Warning,
                _ => GH_RuntimeMessageLevel.Error,
            };
            AddRuntimeMessage(level, diagnostic.Code + ": " + diagnostic.Message);
        }
    }
}
