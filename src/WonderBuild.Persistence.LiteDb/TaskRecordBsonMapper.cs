using System.Text.Json;
using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

[BsonMapperFor(typeof(TaskRecord))]
public static partial class TaskRecordBsonMapper
{
    static partial void OnPostDeserialize(BsonDocument doc, ref TaskRecord record)
    {
        if (string.IsNullOrEmpty(record.ChallengeLevel) && !string.IsNullOrWhiteSpace(record.GraphJson))
        {
            try
            {
                using var jsonDoc = JsonDocument.Parse(record.GraphJson);
                if (jsonDoc.RootElement.TryGetProperty("Plan", out var planElem) &&
                    planElem.TryGetProperty("ChallengeLevel", out var levelElem))
                {
                    record = record with { ChallengeLevel = levelElem.GetString() };
                }
            }
            catch
            {
                // Non-critical legacy fallback
            }
        }
    }
}