using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dragons.BuildingEnergy.Contracts;
using Dragons.InvisibleDragon.Idd;
using Dragons.InvisibleDragon.Idf;
using Dragons.InvisibleDragon.Model;
using Dragons.UpstreamTracker;
using Hvac=Dragons.InvisibleDragon.Hvac;
using CoreProfile=Dragons.InvisibleDragon.Profile;
using CoreShape=Dragons.InvisibleDragon.Shape;
using CoreConstruction=Dragons.InvisibleDragon.Construction.Construction;

namespace Dragons.SimpleDragon.Tests;

public sealed class MainHvacTerminalEmissionTests
{
    [Fact]
    public void EmitsTerminalEquipmentAndAppliesFloorLayersInPlace()
    {
        string root=TrustedEvidenceRecorder.SourceRoot;
        string refs=Path.Combine(root,"fixtures","reference","python-0.8.2");
        byte[] bytes=File.ReadAllBytes(Path.Combine(refs,"hvac-terminal-emission.json"));
        string binding="sha256:"+Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        using var file=JsonDocument.Parse(bytes);
        var f=file.RootElement;
        byte[] grm=File.ReadAllBytes(Path.Combine(root,f.GetProperty("grm").GetString()!));
        Assert.Equal(f.GetProperty("grm_sha256").GetString(),Convert.ToHexString(SHA256.HashData(grm)).ToLowerInvariant());
        var seed=GreenRetrofitConverter.Convert(GrmReader.Read(Encoding.UTF8.GetString(grm)).RequireModel()).RequireEnergyModel().Zones[0];
        var profile=new CoreProfile.Profile(seed.Profile.Id,seed.Profile.Name,seed.Profile.HeatingSetpoint,seed.Profile.CoolingSetpoint,
            CoreProfile.Schedule.Constant("Terminal availability",1d,CoreProfile.ScheduleType.OnOff), seed.Profile.Occupant,seed.Profile.Lighting,
            seed.Profile.Equipment,seed.Profile.HotWater);
        var zone=new CoreShape.Zone(seed.Id,seed.Name,seed.Surfaces,profile,seed.InfiltrationAirChangesPerHour,seed.LightingPowerDensityWattsPerSquareMetre,seed.OutdoorAirFlowCubicMetresPerSecond);
        IddSchema schema=MainHvacPlantEquipmentTests.Schema(refs);
        var sources=MainHvacTerminalTests.Sources();
        var catalog=new Dictionary<string,Hvac.SupplySystem>(StringComparer.Ordinal);
        var seen=new Dictionary<string,List<object>>(StringComparer.Ordinal);
        void Add(string symbol,object row)
        {
            if(!seen.TryGetValue(symbol,out var entries)) seen.Add(symbol,entries=new());
            entries.Add(row);
        }
        var settings=new EnergyModelIdfOptions { UseLegacySimpleDragonHvacTopology=true,UseLegacySimpleDragonDefaultObjectFields=true,
            UseLegacySimpleDragonScheduleMetadata=true,UseLegacySimpleDragonUsedProfileScheduleSelection=true,UseLegacySimpleDragonVentilation=true };
        object Emit(Hvac.SupplyGroup group, JsonElement row)
        {
            var expected=row.TryGetProperty("positive_radiant_receiver_objects",out var distributed)
                ? distributed : row.GetProperty("objects");
            var model=new EnergyModel("Terminals",new[] {zone},new[] {new Hvac.ZoneHvacAssignment(zone.Id,group)});
            IdfDocument doc=model.ToIdfDocument(schema,settings);
            string? designDayInputs=Environment.GetEnvironmentVariable("DRAGONS_RADIANT_DESIGN_DAY_INPUT_DIRECTORY");
            if(!string.IsNullOrEmpty(designDayInputs) && row.TryGetProperty("name",out var candidate))
            {
                string? kind=candidate.GetString() switch
                {
                    "Radiator Boiler custom"=>"Water",
                    "Radiator Steam custom"=>"Steam",
                    "ElectricRadiator electric custom"=>"Electric",
                    _=>null
                };
                if(kind is not null)
                    File.WriteAllText(Path.Combine(designDayInputs,kind+"-native.idf"),IdfWriter.Write(doc));
            }
            var topology=row.GetProperty("assembled_topology");
            var keys=expected.EnumerateArray().Concat(topology.EnumerateArray()).Select(v=>(v.GetProperty("type").GetString()!,v.GetProperty("fields")[0].GetString()!)).ToHashSet();
            var lookup=doc.Where(o=>o.Count>0&&keys.Contains((o.ObjectType,o[0]))).ToDictionary(o=>(o.ObjectType,o[0]));
            var equipmentList=Assert.Single(doc,obj=>obj.ObjectType=="ZoneHVAC:EquipmentList");
            foreach(var item in group.Systems)
            {
                string name=item.ObjectNameFor(zone);
                Assert.Contains(equipmentList.Fields,field=>field.Value==name);
            }
            return new {objects=MainHvacPlantEquipmentTests.CheckObjects(expected,lookup),
                topology=MainHvacPlantEquipmentTests.CheckObjects(topology,lookup)};
        }
        foreach(var row in f.GetProperty("cases").EnumerateArray())
        {
            string family=row.GetProperty("class").GetString()!,name=row.GetProperty("name").GetString()!;
            string? source=row.GetProperty("source").GetString();
            var item=MainHvacTerminalTests.Terminal(family,name,source is null?null:sources[source],row.GetProperty("explicit").GetBoolean());
            catalog.Add(name,item);
            var fp=Emit(new Hvac.SupplyGroup(new[]{item}),row);
            var output=new{name,equipment=fp};
            Add(family+".to_idf_object",output);
            Add("SupplySystem.to_idf_object",output);
        }
        foreach(var row in f.GetProperty("groups").EnumerateArray())
        {
            string[] names=row.GetProperty("members").EnumerateArray().Select(v=>v.GetString()!).ToArray();
            CoreProfile.Schedule?[]? schedules=null;
            if(row.GetProperty("profile_availability_index").ValueKind==JsonValueKind.Number) {
                schedules=new CoreProfile.Schedule?[names.Length];
                schedules[row.GetProperty("profile_availability_index").GetInt32()]=CoreProfile.Schedule.Constant("Explicit terminal off",0d,CoreProfile.ScheduleType.OnOff);
            }
            var group=new Hvac.SupplyGroup(names.Select(n=>catalog[n]),schedules);
            var evidence=new {names,equipment=Emit(group,row)};
            Add("SupplyGroup.to_idf_object",evidence);
            if(row.TryGetProperty("explicit_availability_controller_error",out var controllerError))
            {
                Assert.Equal("'Schedule' object has no attribute 'changetype'",controllerError.GetString());
                var schedule=Assert.Single(group.Availabilities,s=>s is not null);
                Assert.Equal("Explicit terminal off",schedule!.Name);
                Add("SequentialLoadFractionController.run",new {names,python_error=controllerError.GetString(),equipment=evidence.equipment});
            }
        }
        var sample=seed.FloorSurfaces[0];
        var slab=new CoreConstruction("Slab",Assert.IsType<CoreConstruction>(sample.Construction).Layers);
        var opposite=new CoreShape.Surface(new EntityId("Opposite"),"Opposite",sample.Type,slab,CoreShape.SurfaceBoundary.Adiabatic,sample.Polygon);
        var direct=new CoreShape.Surface(new EntityId("Direct"),"Direct",sample.Type,slab,CoreShape.SurfaceBoundary.AdjacentTo(opposite.Id),sample.Polygon);
        var surfaces=new Dictionary<EntityId,CoreShape.Surface>{{direct.Id,direct},{opposite.Id,opposite}};
        var layerZone=new CoreShape.Zone(new EntityId("Layers"),"Layers",new[]{direct},profile);
        foreach(var row in f.GetProperty("radiant_appender").EnumerateArray())
        {
            string family=row.GetProperty("class").GetString()!,label=row.GetProperty("case").GetString()!;
            var supply=MainHvacTerminalTests.Terminal(family,"Panels",sources["Boiler"],false);
            var target=new Hvac.RadiantFloorConstructionAppender(supply,layerZone,surfaces);
            var doc=new IdfDocument(schema,row.GetProperty("input").EnumerateArray().Select(a=>new IdfObject("Construction",
                a.EnumerateArray().Select(v=>v.GetString()),schema["Construction"])));
            var runs=new List<object>();
            foreach(var run in row.GetProperty("runs").EnumerateArray())
            {
                bool failed=false;
                try {target.Run(doc);}
                catch(ArgumentOutOfRangeException) {failed=true;}
                Assert.Equal(run.GetProperty("error").ValueKind!=JsonValueKind.Null,failed);
                var expected=run.GetProperty("objects");
                Assert.Equal(expected.GetArrayLength(),doc.Count);
                var objects=doc.ToDictionary(v=>(v.ObjectType,v[0]));
                runs.Add(new {failed,equipment=MainHvacPlantEquipmentTests.CheckObjects(expected,objects)});
            }
            foreach(string symbol in new[]{"RadiantFloorConstructionAppender","RadiantFloorConstructionAppender.run"})
                Add(symbol,new {family,label,runs});
        }
        var symbols=f.GetProperty("symbols").EnumerateObject().ToArray();
        Assert.Equal(symbols.Length,seen.Count);
        foreach(var prop in symbols)
        {
            string symbol=prop.Name,hash=prop.Value.GetString()!;
            string token=string.Join("-",symbol.Split(['.','_'],StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            TrustedEvidenceRecorder.Record($"idragon-hvac-terminal-emission-{token}-{hash[7..15]}",
                typeof(MainHvacTerminalEmissionTests).FullName+"."+nameof(EmitsTerminalEquipmentAndAppliesFloorLayersInPlace),"not_applicable",
                new {upstream_symbol=symbol,upstream_symbol_sha256=hash,fixture_sha256=binding,observations=seen[symbol]});
        }
    }
}
