using Shadowbox.Core;
using System.Text.Json;
var selection=new AreaSelection("overworld",[new(511,-688),new(800,-688),new(800,-461),new(511,-461)],true,0,0);
var report=AreaInventory.Scan(args[0],selection);var (entities,warnings)=SceneEntities.Read(args[0],selection);
Console.WriteLine(JsonSerializer.Serialize(new {Report=report,Entities=entities.GroupBy(e=>e.Id).ToDictionary(g=>g.Key,g=>g.Count()),Samples=entities.GroupBy(e=>e.Id).Select(g=>g.First()),Warnings=warnings},new JsonSerializerOptions {WriteIndented=true}));
