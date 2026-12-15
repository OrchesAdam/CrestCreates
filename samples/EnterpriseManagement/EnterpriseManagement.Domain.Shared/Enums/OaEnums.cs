using System.Text.Json.Serialization;

namespace EnterpriseManagement.Domain.Shared.Enums;

[JsonConverter(typeof(JsonStringEnumConverter<OaAnnouncementStatus>))]
public enum OaAnnouncementStatus { Draft = 1, Published = 2, Withdrawn = 3 }

[JsonConverter(typeof(JsonStringEnumConverter<OaLeaveType>))]
public enum OaLeaveType { Annual = 1, Sick = 2, Personal = 3 }

/// <summary>OA 单据审批状态（请假/报销共用）：Draft→PendingApproval→Approved|Rejected。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OaRequestStatus>))]
public enum OaRequestStatus { Draft = 1, PendingApproval = 2, Approved = 3, Rejected = 4 }
