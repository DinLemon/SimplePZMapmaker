namespace SimplePZMapmaker.Core;
public static class EnvironmentStyles
{
 public static readonly Dictionary<string,string> Names=new(){["legacy"]="Legacy appearance",["temperate"]="Mixed forest and town",["rural"]="Village and country roads",["urban"]="City and park trees",["dry"]="Dry terrain"};
 public static uint Hash(int x,int y,int seed)=>unchecked((uint)x*73856093u^(uint)y*19349663u^(uint)seed);
 public static string Floor(Terrain terrain,string theme,uint hash)=>terrain switch{Terrain.Forest=>theme=="dry"?"blends_natural_01_80":"blends_natural_01_16",Terrain.Road=>theme=="rural"?"blends_street_01_16":"blends_street_01_0",Terrain.Water=>"blends_natural_02_0",Terrain.Sand=>"blends_natural_01_0",Terrain.Dirt=>"blends_natural_01_64",Terrain.Pavement=>"blends_street_01_48",_=>theme=="dry"?"blends_natural_01_80":"blends_natural_01_32"};
 // Build 42 retains the old vegetation_trees definition but no longer ships its image.
 public static string Tree(string theme,uint hash){if(theme=="legacy")return "e_americanholly_1_2";var species=theme=="dry"?new[]{"e_virginiapine_1_2","e_canadianhemlock_1_2"}:theme=="urban"?new[]{"e_americanholly_1_2","e_redmaple_1_2","e_cockspurhawthorn_1_2"}:new[]{"e_americanholly_1_2","e_canadianhemlock_1_2","e_redmaple_1_2","e_cockspurhawthorn_1_2","e_virginiapine_1_2"};return species[hash%(uint)species.Length];}
 static readonly string[] GrassTufts=["blends_grassoverlays_01_32","blends_grassoverlays_01_33","blends_grassoverlays_01_34","blends_grassoverlays_01_35","blends_grassoverlays_01_36","blends_grassoverlays_01_37","blends_grassoverlays_01_40","blends_grassoverlays_01_41","blends_grassoverlays_01_42","blends_grassoverlays_01_43","blends_grassoverlays_01_44","blends_grassoverlays_01_45","blends_grassoverlays_01_56","blends_grassoverlays_01_57","blends_grassoverlays_01_58","blends_grassoverlays_01_59","blends_grassoverlays_01_60","blends_grassoverlays_01_61"];
 static readonly string[] Wildflowers=["d_generic_1_48","d_generic_1_49","d_generic_1_50","d_generic_1_51","d_generic_1_80","d_generic_1_81","d_generic_1_82","d_generic_1_83","d_generic_1_84","d_generic_1_85"];
 /// <summary>Optional Build 42 grass tuft or groundcover overlay on open rural/temperate grass so verges and yards do not look flat.</summary>
 public static string? GrassOverlay(string theme,uint hash,bool roadside=false){
  if(theme is not("rural" or "temperate"))return null;
  var r=(hash>>8)%100u;
  if(r<5)return Wildflowers[(hash>>16)%(uint)Wildflowers.Length];
  if(r<(roadside?55u:36u))return GrassTufts[(hash>>16)%(uint)GrassTufts.Length];
  return null;
 }
}
