using System.Diagnostics;
using System.Text.Json;
using SimplePZMapmaker.Cli;
using SimplePZMapmaker.Core;
using SimplePZMapmaker.Core.Export;
using SimplePZMapmaker.Web.Services;

const string Usage="""
simplepzmap fetch-cadastre --bounds <south,west,north,east> --out survey.geojson [--step-metres 9 | --grid 4] [--layers parcels,buildings] [--expected-region 52]
simplepzmap geographic-warp <warp-spec.json> --out reference.json
simplepzmap fetch --bounds <south,west,north,east> --out osm.json
simplepzmap build <scene.json> [--out world.pzworld.json] [--export mod.zip] [--report report.json] [--strict] [--game <path>] [mod options]
simplepzmap validate <map.pzmap.json|world.pzworld.json> [--game <path>] [--source data.geojson] [--strict]
simplepzmap export <map.pzmap.json|world.pzworld.json> --out mod.zip [--game <path>] [mod options]
simplepzmap probe <mod.zip> --game <path> [--expect-stairs] [--resource-mod <tiles.zip>]
simplepzmap server-check <mod.zip> --game <path> [--timeout-minutes 10]
simplepzmap conflicts <mod.zip|map.pzmap.json|world.pzworld.json> --game <path> [--mods-dir <dir>]
simplepzmap housing-templates <examples/HousingTemplates>
simplepzmap serve <mod.zip> --game <path> [--server-dir <dir>] [--port 16261] [--fresh]
simplepzmap doctor <map.pzmap.json|world.pzworld.json> [--game <path>] [--report report.json] [--strict]
simplepzmap tile-compare <before.tiles> --against <after.tiles> [--report report.json]
simplepzmap building-import <building.tbx|building.tmx> --out building.pzbuilding.json [--allow-lossy] [--report report.json]
simplepzmap building-export <building.pzbuilding.json> --format <tbx|tmx> --out building.tbx [--allow-lossy] [--report report.json]
simplepzmap tiles <tileset.json> --out tiles.zip [--game <path>] [--install] [--mods-dir <dir>]

mod options: --mod-id <id> --map-folder <name> --mod-name "<title>" --common-maps --install [--mods-dir <dir>]
--game checks every tile name against the installed Build 42 tile definitions and validates resources.
--strict fails the command when the seam check finds lost or duplicated source features.
--save-workspace (build) also saves the world as an editor section workspace (open it under World > Section workspaces).
""";
try{return Run(args);}
catch(ArgumentException e){Console.Error.WriteLine("error: "+e.Message);return 1;}
catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or HttpRequestException or TimeoutException){Console.Error.WriteLine("error: "+e.Message);return 1;}

static int Run(string[] args){
 if(args.Length>1&&args[0]=="geographic-warp"){
  var warpOptions=Options(args[2..]);if(warpOptions.Keys.Any(k=>k!="--out"))throw new ArgumentException("geographic-warp accepts --out reference.json.");
  var output=Path.GetFullPath(warpOptions.GetValueOrDefault("--out")??throw new ArgumentException("geographic-warp needs --out reference.json."));
  var warpInput=Path.GetFullPath(args[1]);if(new FileInfo(warpInput).Length>128*1024)throw new ArgumentException("Warp specification exceeds 128 KiB.");
  var request=JsonSerializer.Deserialize<GeographicWarpRequest>(File.ReadAllText(warpInput),NativeMapExporter.JsonOptions)??throw new ArgumentException("Expected reference and options.");var result=GeographicWarpProposal.Create(request);
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);var temporary=output+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.WriteAllText(temporary,JsonSerializer.Serialize(result.Reference,NativeMapExporter.JsonOptions));File.Move(temporary,output,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
  Console.WriteLine($"Common warp: {result.Width} x {result.Height}; min determinant {result.MinimumDeterminant:G6}. {result.Notice}");return 0;
 }
 if(args.Length>0&&args[0]=="fetch-cadastre")return CadastreCommands.RunAsync(Options(args[1..])).GetAwaiter().GetResult();
 if(args.Length>0&&args[0]=="fetch")return Fetch(Options(args[1..]));
 if(args.Length<2||args[0] is "-h" or "--help"){Console.WriteLine(Usage);return args.Length==0||args[0] is "-h" or "--help"?0:2;}
 var command=args[0];var input=Path.GetFullPath(args[1]);var options=Options(args[2..]);
 string? Option(string name)=>options.GetValueOrDefault(name);bool Flag(string name)=>options.ContainsKey(name);
 var workspace=Environment.GetEnvironmentVariable("PZMAP_WORKSPACE")??Directory.GetCurrentDirectory();
 GameAssetCatalog? assets=null;if(Option("--game") is {} game){assets=new GameAssetCatalog(workspace,Path.GetFullPath(game));if(!assets.Ready)throw new ArgumentException("No Build 42 tile definitions found: "+(assets.Error??game));Console.WriteLine($"game: {assets.GamePath} ({assets.Count} tiles)");}
 var catalog=assets??new GameAssetCatalog(workspace,"");var models=new StaticModelCatalog(catalog);
 NativeModOptions? Mod(NativeModOptions? scene){var o=new NativeModOptions(Option("--mod-id")??scene?.ModId,Option("--map-folder")??scene?.MapFolder,Option("--mod-name")??scene?.Name,Flag("--common-maps")||scene?.CommonMaps==true,Flag("--install")||scene?.Install==true);NativeModPackage.Validate(o);return o.Renames||o.Install?o:null;}
 switch(command){
  case "doctor":{var (map,world)=Load(input,validate:false);return AuthoringCommands.Doctor(map,world,catalog,models,Option("--report"),Flag("--strict"));}
  case "tile-compare":return AuthoringCommands.CompareTiles(input,Path.GetFullPath(Option("--against")??throw new ArgumentException("tile-compare needs --against <after.tiles>.")),Option("--report"));
  case "building-import":return AuthoringCommands.Exchange(input,Option("--out")??throw new ArgumentException("building-import needs --out."),Path.GetExtension(input).TrimStart('.'),true,Flag("--allow-lossy"),Option("--report"));
  case "building-export":return AuthoringCommands.Exchange(input,Option("--out")??throw new ArgumentException("building-export needs --out."),Option("--format")??throw new ArgumentException("building-export needs --format tbx or tmx."),false,Flag("--allow-lossy"),Option("--report"));
  case "build":{
   var scene=SceneBuilder.Read(input);
   if(assets is not null&&scene.ResourceMods.Count>0){var modsRoot=Option("--mods-dir")??NativeModPackage.DefaultModsDirectory();assets.DiscoverMods([modsRoot]);assets.ActivateMods([..scene.ResourceMods]);Console.WriteLine($"mods: {string.Join(", ",scene.ResourceMods)} ({assets.Count} tiles)");}
   var build=SceneBuilder.Build(scene,Path.GetDirectoryName(input)!,w=>WorldEndpoints.Validate(w,catalog,models),Console.WriteLine);
   foreach(var w in build.Warnings)Console.WriteLine("note: "+w);
   var world=build.World;Console.WriteLine($"world {world.Name}: {world.Maps.Count} sections, {world.Maps.Sum(m=>m.Project.Buildings.Count)} section buildings, {world.Buildings.Count} shared buildings, {world.Fences.Count} shared fences");
   var failed=Report(build.Report,Option("--report"));if(assets is not null){failed|=CheckTiles(world,assets);failed|=Conflicts(CellConflicts.Cells(world),assets.GamePath,Option("--mods-dir"),scene.Export?.MapFolder??scene.Export?.ModId);}
   var output=Path.GetFullPath(Option("--out")??Path.ChangeExtension(input,null)+".pzworld.json");Directory.CreateDirectory(Path.GetDirectoryName(output)!);using(var file=File.Create(output))JsonSerializer.Serialize(file,world,NativeMapExporter.JsonOptions);Console.WriteLine("wrote "+output);
   if(Option("--export") is {} target)Export(s=>NativeWorldExporter.ExportToStream(world,s),Path.GetFullPath(target),Mod(scene.Export),Option("--mods-dir"));
   if(Flag("--save-workspace")){using var store=new WorldStore(Path.Combine(workspace,"work","world-recovery"));store.SaveAsync(world.Id,world).GetAwaiter().GetResult();Console.WriteLine($"saved section workspace {world.Id} under {Path.Combine(workspace,"work","world-recovery")}; open it in the editor under World > Section workspaces");}
   return failed&&Flag("--strict")?1:0;}
  case "validate":{
   var (map,world)=Load(input);var failed=false;
   if(world is not null){WorldEndpoints.Validate(world,catalog,models);Console.WriteLine($"world {world.Name}: valid, {world.Maps.Count} sections");if(Option("--source") is {} source)failed|=Report(GeographicImporter.TransferCheck(File.ReadAllText(Path.GetFullPath(source)),world),Option("--report"));if(assets is not null)failed|=CheckTiles(world,assets);}
   else{AssetRules.Project(map!,catalog);models.Validate(map!);Console.WriteLine($"map {map!.Name}: valid, format {map.Version}");if(assets is not null)failed|=CheckTiles(map,assets);}
   return failed?1:0;}
  case "export":{
   var target=Option("--out")??throw new ArgumentException("export needs --out <mod.zip>.");var (map,world)=Load(input);
   if(world is not null){WorldEndpoints.Validate(world,catalog,models);Export(s=>NativeWorldExporter.ExportToStream(world,s),Path.GetFullPath(target),Mod(null),Option("--mods-dir"));}
   else{AssetRules.Project(map!,catalog);models.Validate(map!);Export(s=>NativeMapExporter.ExportToStream(map!,s),Path.GetFullPath(target),Mod(null),Option("--mods-dir"));}
   return 0;}
  case "tiles":{
   var target=Path.GetFullPath(Option("--out")??throw new ArgumentException("tiles needs --out <tiles.zip>."));var mod=TilesetSpec.Read(input,assets);
   using(var file=File.Create(target))TilesetBuilder.Write(mod,file);Console.WriteLine($"wrote {target}: {mod.Sprites.Count} tiles {mod.Tileset}_0..{mod.Sprites.Count-1}, tiledef {mod.FileNumber}");
   if(Flag("--install")){using var archive=File.OpenRead(target);Console.WriteLine("installed "+NativeModPackage.Install(archive,Option("--mods-dir")??NativeModPackage.DefaultModsDirectory()));}
   return 0;}
  case "server-check":{
   var minutes=int.TryParse(Option("--timeout-minutes"),out var m)?m:10;var result=ServerCheck.Run(input,Option("--game")??throw new ArgumentException("server-check needs --game <Build 42 installation>."),TimeSpan.FromMinutes(minutes),Console.WriteLine);
   for(var i=0;i<result.Probes.Count;i++){var (point,building,room)=result.Probes[i];Console.WriteLine($"server metagrid {point.X},{point.Y} {point.Name}: building={building.ToString().ToLowerInvariant()} room={room??"none"} zones={(result.Zones.GetValueOrDefault(i) is {Length:>0} z?z:"none")}{(building==point.ExpectBuilding?"":" UNEXPECTED")}");}
   foreach(var s in result.Spawns)Console.WriteLine($"server spawn region {s.Region}: {s.Professions} professions, {s.Points} spawn points, {s.Inside} inside buildings");
   Console.WriteLine($"server started: {result.Started}; stopped cleanly: {result.Stopped}; {(result.Passed?"server check: passed":"server check: FAILED")}");
   if(!result.Passed)File.WriteAllText(Path.ChangeExtension(input,null)+".server.log",result.Log);
   return result.Passed?0:1;}
  case "conflicts":{
   var installation=Option("--game")??throw new ArgumentException("conflicts needs --game <Build 42 installation>.");HashSet<(int X,int Y)> cells;string? own=null;
   if(input.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)){using var zip=System.IO.Compression.ZipFile.OpenRead(input);cells=CellConflicts.Cells(zip);own=zip.Entries.Select(e=>e.FullName.Split('/')).Where(p=>p.Length>4&&p[^3]=="maps"&&p[^4]=="media").Select(p=>p[^2]).FirstOrDefault();}
   else{var (map,world)=Load(input);cells=world is not null?CellConflicts.Cells(world):CellConflicts.Cells(map!);}
   return Conflicts(cells,Path.GetFullPath(installation),Option("--mods-dir"),own)?1:0;}
  case "housing-templates":return HousingExamples.Refresh(input,Console.WriteLine);
  case "serve":return PlaytestServer.Run(input,Option("--game")??throw new ArgumentException("serve needs --game <Build 42 installation>."),Option("--server-dir")??Path.Combine(workspace,"work","playtest-server",Path.GetFileNameWithoutExtension(input)),Flag("--fresh"),int.TryParse(Option("--port"),out var port)?port:16261,Console.WriteLine);
  case "probe":return Probe(input,Option("--game")??throw new ArgumentException("probe needs --game <Build 42 installation>."),Flag("--expect-stairs"),Option("--resource-mod"));
  default:Console.Error.WriteLine(Usage);return 2;
 }
}
/// <summary>Prints the installed maps (game, Workshop, local mods) that use one of the cells; true when the game's own maps are hit.</summary>
static bool Conflicts(HashSet<(int X,int Y)> cells,string game,string? modsDirectory,string? own){
 var mods=modsDirectory??NativeModPackage.DefaultModsDirectory();var conflicts=CellConflicts.Check(cells,CellConflicts.Installed(game,Directory.Exists(mods)?mods:null),own);
 foreach(var c in conflicts)Console.WriteLine($"cell conflict: {c.Count} cell(s) shared with {c.Source} map '{c.Map}', first {c.First.X},{c.First.Y}");
 Console.WriteLine(conflicts.Count==0?$"cells: none of {cells.Count} is used by an installed map":$"cells: {conflicts.Sum(c=>c.Count)} shared with {conflicts.Count} installed map(s); move the map with the scene origin (originCellX/originCellY) or skip loading them together");
 return conflicts.Any(c=>c.Source=="game");
}
/// <summary>Downloads OpenStreetMap data with the editor's own client: tiled Overpass requests, retries, provider fallback and a seven-day cache.</summary>
static int Fetch(Dictionary<string,string> options){
 var parts=(options.GetValueOrDefault("--bounds")??throw new ArgumentException("fetch needs --bounds south,west,north,east.")).Split(',').Select(v=>double.Parse(v,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
 if(parts.Length!=4)throw new ArgumentException("--bounds takes four numbers: south,west,north,east.");var target=Path.GetFullPath(options.GetValueOrDefault("--out")??throw new ArgumentException("fetch needs --out osm.json."));
 var workspace=Environment.GetEnvironmentVariable("PZMAP_WORKSPACE")??Directory.GetCurrentDirectory();using var client=new OsmClient(Path.Combine(workspace,"work","geodata-cache"));
 var download=client.FetchTiledDetailed(new GeoBounds{South=parts[0],West=parts[1],North=parts[2],East=parts[3]},CancellationToken.None,null,64_000_000).GetAwaiter().GetResult();
 File.WriteAllText(target,download.Data);foreach(var w in download.Warnings)Console.WriteLine("note: "+w);
 Console.WriteLine($"wrote {target}: {download.Source}, data date {download.DataTimestamp??"not specified"}, {download.Requests} requests{(download.FromCache?" (cache)":"")}. Map data (c) OpenStreetMap contributors, ODbL 1.0.");
 return 0;
}
static Dictionary<string,string> Options(string[] args){
 var flags=new HashSet<string>{"--common-maps","--install","--strict","--expect-stairs","--save-workspace","--fresh","--allow-lossy"};var result=new Dictionary<string,string>(StringComparer.Ordinal);
 for(var i=0;i<args.Length;i++){if(!args[i].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("Unexpected argument: "+args[i]);if(flags.Contains(args[i])){result[args[i]]="true";continue;}if(i+1>=args.Length)throw new ArgumentException(args[i]+" needs a value.");result[args[i]]=args[++i];}
 return result;
}
static (MapProject? Map,WorldProject? World) Load(string path,bool validate=true){
 using var document=JsonDocument.Parse(File.ReadAllText(path),new JsonDocumentOptions{MaxDepth=64});
 var format=document.RootElement.TryGetProperty("format",out var f)?f.GetString():null;
 if(format=="SimplePZWorld")return(null,document.RootElement.Deserialize<WorldProject>(NativeMapExporter.JsonOptions));
 var map=document.RootElement.Deserialize<MapProject>(NativeMapExporter.JsonOptions)??throw new ArgumentException("The project file is empty.");if(validate)ProjectValidator.Validate(map);return(map,null);
}
static bool Report(TransferReport report,string? file){
 foreach(var (kind,o) in report.ByKind.OrderBy(k=>k.Key))Console.WriteLine($"seam check {kind}: placed-section {o.PlacedSection}, placed-world {o.PlacedWorld}, evidence {o.Evidence}, lost {o.Lost}, duplicated {o.Duplicated}");
 foreach(var (reason,count) in report.EvidenceReasons.OrderByDescending(r=>r.Value))Console.WriteLine($"  evidence {count}: {reason}");
 foreach(var problem in report.Problems)Console.WriteLine("  "+problem);
 Console.WriteLine(report.Passed?"seam check: passed":"seam check: FAILED");
 if(file is not null)File.WriteAllText(Path.GetFullPath(file),JsonSerializer.Serialize(new{passed=report.Passed,byKind=report.ByKind,evidenceReasons=report.EvidenceReasons,problems=report.Problems},new JsonSerializerOptions(NativeMapExporter.JsonOptions){WriteIndented=true}));
 return !report.Passed;
}
/// <summary>Every tile the native exporter would write must exist in the installed game's tile definitions (or an active mod).</summary>
static bool CheckTiles(object project,GameAssetCatalog assets){
 var sections=project is WorldProject world?world.Maps.Select(m=>WorldAssembler.ProjectSection(world,m)):[(MapProject)project];var missing=new SortedSet<string>(StringComparer.Ordinal);var total=0;
 foreach(var p in sections)foreach(var id in NativeScene.ResourceIds(p).Concat(p.Fences.Count>0?FenceLines.Compose(p.Fences,p.FenceStyles,p.GateStyles,p.Width,p.Height).Pieces.Select(x=>x.Tile):[])){total++;try{assets.Get(id);}catch(ArgumentException){missing.Add(id);}}
 Console.WriteLine(missing.Count==0?$"tiles: all {total} references exist in the game":$"tiles: {missing.Count} unknown tile names: {string.Join(", ",missing.Take(40))}");
 return missing.Count>0;
}
static void Export(Action<Stream> write,string target,NativeModOptions? package,string? modsDirectory){
 Directory.CreateDirectory(Path.GetDirectoryName(target)!);var temporary=target+".tmp";try{
  using(var file=File.Create(temporary))write(file);
  if(package?.Renames==true){using(var source=File.OpenRead(temporary))using(var file=File.Create(target))NativeModPackage.Repack(source,file,package);}else File.Copy(temporary,target,true);
 }finally{if(File.Exists(temporary))File.Delete(temporary);}
 Console.WriteLine("wrote "+target);
 if(package?.Install==true){using var archive=File.OpenRead(target);Console.WriteLine("installed "+NativeModPackage.Install(archive,modsDirectory??NativeModPackage.DefaultModsDirectory()));}
}
/// <summary>Runs scripts/verify-game-runtime.ps1: the installed game's own classes load the lot headers, chunks, rooms and stairs.</summary>
static int Probe(string archive,string game,bool expectStairs,string? resourceMod=null){
 var script=new[]{AppContext.BaseDirectory,Directory.GetCurrentDirectory()}.Select(d=>Path.Combine(d,"scripts","verify-game-runtime.ps1")).Concat(Ancestors(AppContext.BaseDirectory).Select(d=>Path.Combine(d,"scripts","verify-game-runtime.ps1"))).FirstOrDefault(File.Exists)??throw new ArgumentException("scripts/verify-game-runtime.ps1 was not found; run probe from the repository.");
 var start=new ProcessStartInfo("powershell",["-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-MapArchive",archive,"-GamePath",Path.GetFullPath(game),..(expectStairs?Array.Empty<string>():["-NoStairs"]),..(resourceMod is null?Array.Empty<string>():["-TileModArchive",Path.GetFullPath(resourceMod)])]){UseShellExecute=false,CreateNoWindow=true};
 start.Environment.Remove("PSModulePath");start.RedirectStandardOutput=true;start.RedirectStandardError=true;
 using var process=Process.Start(start)??throw new ArgumentException("Could not start PowerShell.");
 var stdout=process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput());var stderr=process.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError());
 process.WaitForExit();Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();return process.ExitCode==0?0:1;
}
static IEnumerable<string> Ancestors(string directory){for(var d=new DirectoryInfo(directory);d is not null;d=d.Parent)yield return d.FullName;}
