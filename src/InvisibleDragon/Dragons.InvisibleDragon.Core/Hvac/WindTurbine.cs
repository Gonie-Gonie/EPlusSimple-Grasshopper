using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Internal;
using Dragons.InvisibleDragon.Model;

namespace Dragons.InvisibleDragon.Hvac;

public sealed class WindTurbine : HvacSystem
{
    public WindTurbine(EntityId id, string name, double capacity, string type) : base(id, name)
    {
        Capacity = DomainGuard.Positive(capacity, nameof(capacity));
        Type = type is "horizontal" or "vertical" ? type : throw new ArgumentOutOfRangeException(nameof(type));
    }

    public double Capacity { get; }
    public string Type { get; }

    public override string ToString() => FormattableString.Invariant($"{Capacity:F1}W WindTurbine {Name} ({Type})");

    public IReadOnlyList<IdfObject> ToIdfObjects(IdfGenerationContext context)
    {
        const double density = 1.225;
        const double efficiency = 0.835;
        const double ratedWindSpeed = 11;
        const int blades = 3;
        bool horizontal = Type == "horizontal";
        double tipSpeedRatio = horizontal ? 5 : 3;
        double coefficient = horizontal ? 0.25 : 0.20;
        double sweptArea = Capacity / (0.5 * density * efficiency * coefficient * Math.Pow(ratedWindSpeed, 3));
        double diameter = Math.Sqrt(horizontal ? 4 * sweptArea / Math.PI : sweptArea / 1.5);
        double rotorSpeed = 60 * tipSpeedRatio * ratedWindSpeed / (Math.PI * diameter);

        double? chordArea = null;
        const double drag = 0.05;
        const double lift = 0.9;
        if (!horizontal)
        {
            const double induced = 2d / 3d;
            const double azimuth = Math.PI / 6;
            double angle = Math.Atan(induced * Math.Sin(azimuth) / (tipSpeedRatio + induced * Math.Cos(azimuth)));
            // The upstream preset applies this second conversion when sizing a vertical rotor.
            double sourceAngle = angle * Math.PI / 180;
            double tangential = Math.Abs(lift * Math.Sin(sourceAngle) - drag * Math.Cos(sourceAngle));
            chordArea = Capacity / (efficiency * 0.5 * density * blades * tangential * tipSpeedRatio
                * (tipSpeedRatio * tipSpeedRatio + induced * induced) * Math.Pow(ratedWindSpeed, 3));
        }

        string turbine = "WindTurbine:" + Name;
        string generators = "Generator4WindTurbine:" + Name;
        var turbineFields = new List<object?>
        {
            turbine, "ALLON", horizontal ? "HorizontalAxisWindTurbine" : "VerticalAxisWindTurbine",
            "VariableSpeedFixedPitch", rotorSpeed, diameter, 10, blades, Capacity / efficiency,
            ratedWindSpeed, horizontal ? 3.5 : 3, 25, efficiency, tipSpeedRatio,
        };
        if (horizontal)
        {
            turbineFields.Add(coefficient);
        }
        else
        {
            turbineFields.AddRange(new object?[] { null, null, null, chordArea, drag, lift });
        }
        IdfObject[] objects =
        {
            context.CreateRaw("Generator:WindTurbine", turbineFields.ToArray()),
            context.CreateRaw("ElectricLoadCenter:Generators", generators, turbine, "Generator:WindTurbine", Capacity, "ALLON"),
            context.CreateRaw("ElectricLoadCenter:Distribution", "Distribution4WindTurbine:" + Name, generators,
                "Baseload", null, null, null, "AlternatingCurrent"),
        };
        // Upstream uses ignore_default=True here. Supplying C1–C6 selects a
        // different horizontal-axis power model in EnergyPlus.
        foreach (IdfObject item in objects)
        {
            item.IgnoreDefaults = true;
        }
        return objects;
    }
}
