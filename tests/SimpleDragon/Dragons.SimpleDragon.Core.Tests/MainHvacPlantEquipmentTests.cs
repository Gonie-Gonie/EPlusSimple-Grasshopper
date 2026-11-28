using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using Hvac = Dragons.InvisibleDragon.Hvac;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacPlantEquipmentTests
{
    [Fact]
    public void EmitsCurrentSourceTowerAndGeneratorEquipment()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,"upstream","main.lock.json"))) root = root.Parent;
        string refs = Path.Combine(root!.FullName, "fixtures","reference","python-0.8.2");
        byte[] bytes = File.ReadAllBytes(Path.Combine(refs,"hvac-plant-equipment.json"));
        string binding = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using var corpus = JsonDocument.Parse(bytes);
        var context = new IdfGenerationContext(Schema(refs),new EnergyModelIdfOptions {
            UseLegacySimpleDragonHvacTopology = true, UseLegacySimpleDragonScheduleMetadata = true });
        var observations = new Dictionary<string,List<object>>(StringComparer.Ordinal);
        void Add(string symbol,object value)
        {
            if (!observations.TryGetValue(symbol,out var list)) observations.Add(symbol,list=new());
            list.Add(value);
        }
        Assert.True(typeof(Hvac.SourceSystem).IsAbstract);
        Assert.True(typeof(Hvac.CoolingTower).IsAbstract);
        foreach (var key in new[] { "sources", "towers" })
        foreach (var row in corpus.RootElement.GetProperty(key).EnumerateArray())
        {
            string family = row.GetProperty("class").GetString()!;
            string name = row.GetProperty("name").GetString()!;
            double? capacity = row.GetProperty("capacity").ValueKind == JsonValueKind.Null ? null : row.GetProperty("capacity").GetDouble();
            string? compressor = row.TryGetProperty("compressor",out var c) ? c.GetString() : null;
            Func<IReadOnlyList<IdfObject>> emit;
            Dictionary<string,object?> state;
            if (key=="towers")
            {
                Hvac.CoolingTower tower = Tower(family, "Condenser "+name,capacity);
                var chiller = new Hvac.Chiller(new EntityId("Chiller"),name,4.5,Hvac.CompressorType.Turbo,tower,capacity);
                emit=()=>tower.ToIdfObjects(context,chiller);
                state=new() { ["name"]=tower.Name,["capacity"]=tower.NominalCapacityWatts,["pump_efficiency"]=tower.PumpMotorEfficiency };
            }
            else
            {
                Hvac.SourceSystem source = Source(family,name,capacity,compressor);
                emit=()=>source.ToIdfObjects(context);
                state=State(source);
            }
            var expectedState=row.GetProperty("state");
            Assert.Equal(expectedState.EnumerateObject().Count(),state.Count);
            foreach (var prop in expectedState.EnumerateObject())
            {
                object? value=state[prop.Name];
                if(prop.Value.ValueKind==JsonValueKind.Number) Assert.Equal(prop.Value.GetDouble(),Assert.IsType<double>(value));
                else if(prop.Value.ValueKind==JsonValueKind.Null) Assert.Null(value);
                else Assert.Equal(prop.Value.GetString(),Assert.IsType<string>(value));
            }
            var objects=emit();
            var second=emit();
            Assert.Equal(objects.Count,second.Count);
            Assert.All(objects.Zip(second),pair=>Assert.NotSame(pair.First,pair.Second));
            var lookup=objects.ToDictionary(o=>(o.ObjectType,o[0]));
            foreach (var obj in objects) obj.ApplyDefaults();
            JsonElement expected=row.GetProperty("objects");
            Assert.Equal(expected.GetArrayLength(),lookup.Count);
            var fingerprint=CheckObjects(expected,lookup);
            var disposition=new {family,name,compressor,state};
            var emission=new {family,name,compressor,equipment=fingerprint};
            Add(family,disposition);
            if (key=="towers")
            {
                Add("CoolingTower",disposition);
                Add("CoolingTower.__init__",disposition);
                Add("CoolingTower.to_idf_object",emission);
                var main=CheckObjects(row.GetProperty("main"),lookup);
                Add(family+".to_idf_main_object",new {family,name,compressor,equipment=main});
                Add("CoolingTower.to_idf_main_object",new {family,name,compressor,equipment=main});
            }
            else
            {
                Add("SourceSystem",disposition);
                Add("SourceSystem.to_idf_object",emission);
                Add(family+".__init__",disposition);
                Add(family+".to_idf_object",emission);
                if(row.TryGetProperty("curves",out var curves))
                    Add("CompressorType.to_idf_curve_object",new {family,name,compressor,equipment=CheckObjects(curves,lookup)});
                if(row.TryGetProperty("generator",out var generator))
                    Add("Boiler.to_idf_object_as_generator",new {family,name,compressor,equipment=CheckObjects(generator,lookup)});
            }
        }
        foreach(var invalid in corpus.RootElement.GetProperty("negative_capacities").EnumerateObject())
        {
            string family=invalid.Name;
            int capacity=invalid.Value.GetInt32();
            Assert.Equal(-1,capacity);
            if(family.EndsWith("CoolingTower",StringComparison.Ordinal)) {
                Assert.Throws<ArgumentOutOfRangeException>(()=>Tower(family,"Bad",capacity));
                Add("CoolingTower.__init__",new {family,negative_capacity=capacity,native_rejected=true});
            } else {
                Assert.Throws<ArgumentOutOfRangeException>(()=>Source(family,"Bad",capacity,"turbo"));
                Add(family+".__init__",new {family,negative_capacity=capacity,native_rejected=true});
            }
        }
        var symbols=corpus.RootElement.GetProperty("symbols").EnumerateObject().ToArray();
        Assert.Equal(symbols.Length,observations.Count);
        foreach(var sym in symbols)
        {
            string symbol=sym.Name,hash=sym.Value.GetString()!;
            string token=string.Join("-",symbol.Split(['.','_'],StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-hvac-equipment-{token}-{hash[7..15]}",
                typeof(MainHvacPlantEquipmentTests).FullName+"."+nameof(EmitsCurrentSourceTowerAndGeneratorEquipment),"not_applicable",
                new {upstream_symbol=symbol,upstream_symbol_sha256=hash,fixture_sha256=binding,observations=observations[symbol]});
        }
    }

    internal static object CheckObjects(JsonElement expected,Dictionary<(string,string),IdfObject> lookup)
    {
        var lines=new List<string>();
        foreach(var entry in expected.EnumerateArray())
        {
            string type=entry.GetProperty("type").GetString()!;
            var fields=entry.GetProperty("fields");
            string name=fields[0].GetString()!;
            Assert.True(lookup.TryGetValue((type,name),out var actual),type+" "+name);
            var tokens=new List<string> {type.ToUpperInvariant()};
            for(int i=0;i<Math.Max(fields.GetArrayLength(),actual!.Count);i++)
            {
                string defaultValue=actual.Definition?.ResolveField(i)?.DefaultValue ?? string.Empty;
                string py=i<fields.GetArrayLength()? fields[i].ToString():string.Empty;
                string native=i<actual.Count? actual[i]:string.Empty;
                string a=Token(py.Length==0?defaultValue:py);
                string b=Token(native.Length==0?defaultValue:native);
                Assert.True(a==b,$"{type}/{name}[{i}]: Python '{a}', native '{b}'");
                if(i<fields.GetArrayLength()) tokens.Add(b);
            }
            lines.Add(string.Join("\t",tokens));
        }
        string text=string.Join("\n",lines.Order(StringComparer.Ordinal));
        return new {count=lines.Count,sha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant()};
    }

    private static string Token(string value)
    {
        if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double numeric))
            return "s:"+value.ToUpperInvariant();
        return "n:"+BitConverter.DoubleToInt64Bits(numeric==0d?0d:numeric).ToString("x16",CultureInfo.InvariantCulture);
    }

    private static Dictionary<string,object?> State(Hvac.SourceSystem item)
    {
        Dictionary<string,object?> result=item switch
        {
            Hvac.HeatPump h=>new(){["fuel"]=h.Fuel.ToString(),["heating_cop"]=h.HeatingCoefficientOfPerformance,
                ["cooling_cop"]=h.CoolingCoefficientOfPerformance,["heating_capacity"]=h.HeatingCapacityWatts,["cooling_capacity"]=h.CoolingCapacityWatts},
            Hvac.Boiler b=>new(){["fuel"]=b.Fuel.ToString(),["efficiency"]=b.NominalThermalEfficiency,
                ["capacity"]=b.NominalCapacityWatts,["pump_efficiency"]=b.PumpMotorEfficiency,["setpoint_temperature"]=b.SetpointTemperatureCelsius},
            Hvac.SteamBoiler b=>new(){["fuel"]=b.Fuel.ToString(),["efficiency"]=b.Efficiency,["capacity"]=b.NominalCapacityWatts,
                ["pump_efficiency"]=b.PumpMotorEfficiency,["setpoint_temperature"]=b.SetpointTemperatureCelsius,
                ["maximum_operating_pressure"]=b.MaximumOperatingPressure,["degree_of_subcooling"]=b.DegreeOfSubcooling},
            Hvac.DistrictCooling d=>new(){["capacity"]=d.NominalCapacityWatts,["pump_efficiency"]=d.PumpMotorEfficiency},
            Hvac.DistrictHeating d=>new(){["capacity"]=d.NominalCapacityWatts,["pump_efficiency"]=d.PumpMotorEfficiency},
            Hvac.Chiller c=>new(){["capacity"]=c.NominalCapacityWatts,["cop"]=c.ReferenceCoefficientOfPerformance,
                ["compressor"]=c.Compressor.ToString().ToLowerInvariant(),["coolingtower"]=c.CoolingTower.Name,
                ["pump_efficiency"]=c.PumpMotorEfficiency,["setpoint_temperature"]=c.SetpointTemperatureCelsius},
            Hvac.AbsorptionChiller c=>new(){["capacity"]=c.NominalCapacityWatts,["cop"]=c.ThermalCoefficientOfPerformance,
                ["heatsource"]=c.HeatSource.Name,["coolingtower"]=c.CoolingTower.Name,
                ["pump_efficiency"]=c.PumpMotorEfficiency,["setpoint_temperature"]=c.SetpointTemperatureCelsius},
            _=>throw new InvalidDataException(item.GetType().Name)
        };
        result.Add("name",item.Name);
        return result;
    }

    internal static IddSchema Schema(string refs)
    {
        using var stream = File.OpenRead(Path.Combine(refs,"idd-26.2.0.schema.json.gz"));
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        using var file = JsonDocument.Parse(gz);
        var root = file.RootElement;
        var objects = new List<IddObjectDefinition>();
        foreach (var o in root.GetProperty("objects").EnumerateArray())
        {
            var fields = o.GetProperty("fields").EnumerateArray().Select(p => new IddFieldDefinition(
                p.GetProperty("token").GetString()!, p.GetProperty("position").GetInt32(),
                p.GetProperty("kind").GetString()=="alpha" ? IddFieldKind.Alpha : IddFieldKind.Numeric,
                p.GetProperty("name").GetString()!, defaultValue:p.GetProperty("default_value").GetString(),
                beginsExtensible:p.GetProperty("begins_extensible").GetBoolean()));
            objects.Add(new IddObjectDefinition(o.GetProperty("name").GetString()!,o.GetProperty("group").GetString()!,fields,
                minimumFields:o.GetProperty("minimum_fields").GetInt32(),
                extensibleGroupSize:o.GetProperty("extensible_group_size").GetInt32()));
        }
        return new IddSchema(root.GetProperty("energyplus_version").GetString()!,root.GetProperty("energyplus_build").GetString()!,
            root.GetProperty("source_sha256").GetString()!,objects);
    }

    private static Hvac.CoolingTower Tower(string family,string name,double? capacity)
    {
        var id=new EntityId("Tower");
        return family switch {
            "OpenSingleSpeedCoolingTower"=>new Hvac.OpenSingleSpeedCoolingTower(id,name,capacity),
            "OpenTwoSpeedCoolingTower"=>new Hvac.OpenTwoSpeedCoolingTower(id,name,capacity),
            "ClosedSingleSpeedCoolingTower"=>new Hvac.ClosedSingleSpeedCoolingTower(id,name,capacity),
            "ClosedTwoSpeedCoolingTower"=>new Hvac.ClosedTwoSpeedCoolingTower(id,name,capacity),
            _=>throw new InvalidDataException(family) };
    }

    private static Hvac.SourceSystem Source(string family,string name,double? capacity,string? compressor)
    {
        var id=new EntityId(family);
        double? auxiliaryCapacity=capacity < 0 ? null : capacity;
        var tower=Tower("OpenSingleSpeedCoolingTower","Source tower",auxiliaryCapacity);
        return family switch {
            "HeatPump"=>new Hvac.HeatPump(id,name,Hvac.Fuel.Electricity,3.2,2.8,capacity,capacity),
            "Boiler"=>new Hvac.Boiler(id,name,Hvac.Fuel.NaturalGas,0.9,capacity),
            "SteamBoiler"=>new Hvac.SteamBoiler(id,name,Hvac.Fuel.NaturalGas,0.85,capacity),
            "DistrictHeating"=>new Hvac.DistrictHeating(id,name,capacity),
            "DistrictCooling"=>new Hvac.DistrictCooling(id,name,capacity),
            "Chiller"=>new Hvac.Chiller(id,name,4.5,Enum.Parse<Hvac.CompressorType>(compressor!,true),tower,capacity),
            "AbsorptionChiller"=>new Hvac.AbsorptionChiller(id,name,0.85,
                new Hvac.Boiler(new EntityId("Gen"),"Generator "+name,Hvac.Fuel.NaturalGas,0.9,auxiliaryCapacity),tower,capacity),
            _=> throw new InvalidDataException(family) };
    }
}
