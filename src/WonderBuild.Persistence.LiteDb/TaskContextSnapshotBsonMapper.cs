using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

[BsonMapperFor(typeof(TaskContextSnapshot))]
public static partial class TaskContextSnapshotBsonMapper
{
}