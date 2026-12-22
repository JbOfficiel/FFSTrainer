// Extracts the bytecode of the game's Blueprints as text. Usage: dump <oodle dll> <output directory>
using System.Text;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.BlueprintDecompiler;
using CUE4Parse.UE4.Versions;

OodleHelper.Initialize(args[0]);
Directory.CreateDirectory(args[1]);
var provider = new DefaultFileProvider(@"C:\Program Files (x86)\Steam\steamapps\common\Fast Food Simulator\ProjectBakery\Content\Paks",
    SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_8), StringComparer.OrdinalIgnoreCase) { ReadScriptData = true };
provider.Initialize();
provider.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
provider.Mount();
provider.PostMount();
// Functions carry no serialized property, so empty mappings are enough to read them.
var mappings = new TypeMappings();
foreach (var n in new[] { "Object", "Field", "Struct", "Function", "DelegateFunction", "SparseDelegateFunction", "Class",
    "BlueprintGeneratedClass", "WidgetBlueprintGeneratedClass", "AnimBlueprintGeneratedClass" })
    mappings.Types[n] = new Struct(mappings, n, null, new Dictionary<int, PropertyInfo>(), 0);
provider.MappingsContainer = new Mappings(mappings);
File.WriteAllLines(Path.Combine(args[1], "_files.txt"), provider.Files.Keys.Order());
int packages = 0, functions = 0;
var errors = new Dictionary<string, int>();
foreach (var file in provider.Files.Keys.Where(k => k.EndsWith(".uasset") && (k.Contains("Content/Blueprints/") || k.Contains("UI/"))).ToList())
{
    try
    {
        var package = provider.LoadPackage(file);
        var text = new StringBuilder();
        for (var i = 0; i < package.ExportMapLength; i++)
        {
            if (package.ExportsLazy[i].Value is not UFunction function) continue;
            text.AppendLine($"=== {function.Name}  flags={function.FunctionFlags}");
            foreach (var c in function.ChildProperties ?? [])
                text.AppendLine($"  # {c.Name} : {c.GetType().Name}{(c is FProperty p ? $" [{p.PropertyFlags}]" : "")}");
            BlueprintDecompilerUtils.Function = function;
            foreach (var e in function.ScriptBytecode ?? [])
            {
                string line;
                try { line = BlueprintDecompilerUtils.GetLineExpression(e); }
                catch (Exception ex) { line = $"<?> {e.GetType().Name} {ex.Message.Split('\n')[0]}"; }
                text.AppendLine($"  {e.StatementIndex,5}: {line}");
            }
            functions++;
        }
        if (text.Length == 0) continue;
        packages++;
        File.WriteAllText(Path.Combine(args[1], file.Split("Content/").Last().Replace('/', '_').Replace(".uasset", ".txt")), text.ToString());
    }
    catch (Exception ex)
    {
        var key = ex.GetType().Name + ": " + ex.Message.Split('\n')[0];
        errors[key] = errors.GetValueOrDefault(key) + 1;
    }
}
Console.WriteLine($"{packages} Blueprints, {functions} fonctions, {errors.Values.Sum()} échecs");
foreach (var e in errors.OrderByDescending(e => e.Value).Take(8)) Console.WriteLine($"{e.Value} {e.Key}");

class Mappings(TypeMappings m) : ITypeMappingsProvider
{
    public TypeMappings MappingsForGame => m;
    public void Load(string path, StringComparer c = null) { }
    public void Load(byte[] bytes, StringComparer c = null) { }
    public void Reload() { }
}
