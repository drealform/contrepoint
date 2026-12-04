using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

[BsonMapperFor(typeof(PlanRecord))]
public static partial class PlanRecordBsonMapper
{
}
