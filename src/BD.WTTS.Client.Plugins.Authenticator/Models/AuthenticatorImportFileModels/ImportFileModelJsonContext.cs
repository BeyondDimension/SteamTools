namespace BD.WTTS.Models;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SteamGuardModel))]
[JsonSerializable(typeof(SdaFileModel))]
[JsonSerializable(typeof(SdaFileConvertToSteamDataModel))]
public partial class ImportFileModelJsonContext : JsonSerializerContext
{

}
