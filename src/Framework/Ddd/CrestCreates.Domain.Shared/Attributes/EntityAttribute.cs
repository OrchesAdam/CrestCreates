using System;

namespace CrestCreates.Domain.Shared.Attributes
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public class EntityAttribute : Attribute
    {
        public bool GenerateRepository { get; set; } = true;
        public bool GenerateAuditing { get; set; } = true;
        public string OrmProvider { get; set; } = "EfCore"; // EfCore, SqlSugar, FreeSql
        public string? TableName { get; set; } // 自定义表名

        /// <summary>
        /// 是否生成权限类，默认为 true
        /// </summary>
        public bool GeneratePermissions { get; set; } = true;

        /// <summary>
        /// 自定义权限列表，如果设置则使用自定义权限而非默认权限
        /// </summary>
        public string[]? CustomPermissions { get; set; }

        /// <summary>
        /// 自动 CRUD 暴露语义资格，默认 <see cref="Attributes.CrudExposure.None"/>。仅当实体声明
        /// <see cref="Attributes.CrudExposure.Full"/> 且另有显式 <c>[GenerateCrudService(typeof(T))]</c>
        /// 时才生成通用 CRUD 表面；None 不阻止持久化、物化、Repository 或显式 Capability。
        /// </summary>
        public CrudExposure CrudExposure { get; set; } = CrudExposure.None;
    }
}
