using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>JSON DataIdentifier 定义</summary>
    public class UdsDataIdentifierJson
    {
        [JsonPropertyName("DataIdentifier")]
        public string DataIdentifier { get; set; } = string.Empty;

        [JsonPropertyName("DidDescription")]
        public string DidDescription { get; set; } = string.Empty;
    }
}
