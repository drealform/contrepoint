using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

[BsonMapperFor(typeof(WorkspaceCommitRecord))]
public static partial class WorkspaceCommitRecordBsonMapper
{
}
