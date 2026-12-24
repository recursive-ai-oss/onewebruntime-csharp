namespace RecursiveAI.OneWebRuntime.Url;

public partial class URL
{
    /// <summary>Creates a <c>blob:</c> URL for a blob (File API §8.3 <c>createObjectURL</c>).</summary>
    public static string CreateObjectURL(Files.Blob obj) => CreateObjectURL((Union<Files.Blob, Media.MediaSource>)obj);
}
