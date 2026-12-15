using System.Text.Json.Serialization;

namespace EnterpriseManagement.Domain.Shared.Enums;

[JsonConverter(typeof(JsonStringEnumConverter<MesProductionOrderStatus>))]
public enum MesProductionOrderStatus { Draft = 1, Released = 2, InProduction = 3, Completed = 4, Closed = 5 }

[JsonConverter(typeof(JsonStringEnumConverter<MesWorkOrderStatus>))]
public enum MesWorkOrderStatus { Planned = 1, InProgress = 2, Completed = 3 }
