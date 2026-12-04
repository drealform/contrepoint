using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

[BsonMapperFor(typeof(SessionRecord))]
public static partial class SessionRecordBsonMapper
{
}