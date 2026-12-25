using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.ServiceName.Domain;

namespace Edvaniq.Services.ServiceName.Infrastructure;

internal sealed class ServiceNameExport : ExportPlan
{
    public ServiceNameExport()
    {
        Table<ExampleItem>("Beispieleinträge");
    }
}