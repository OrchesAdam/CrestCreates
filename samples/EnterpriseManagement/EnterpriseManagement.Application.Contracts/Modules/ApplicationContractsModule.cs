using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Modularity;
using EnterpriseManagement.Domain.Modules;

namespace EnterpriseManagement.Application.Contracts.Modules;

[CrestModule(typeof(DomainModule), Order = -150)]
public class ApplicationContractsModule : ModuleBase
{
}