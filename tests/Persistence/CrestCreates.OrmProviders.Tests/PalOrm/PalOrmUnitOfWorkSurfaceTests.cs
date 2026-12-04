using System.Data.Common;
using System.Linq;
using System.Reflection;
using CrestCreates.Data.PalORM.UnitOfWork;
using FluentAssertions;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// PalORM UoW 公开面守卫（Issue #197 P2 / G2 R2–R3 修订）：
/// 业务可见面不得暴露受管会话、连接或事务对象——这些资源的生命周期必须留在
/// 工作单元的所有权边界内，业务只能经受限命令面（参数化 SQL 文本）参与事务。
/// R3：受管事务在公开面只以不透明身份对象出现；原生事务仅在 internal 集成路径。
/// </summary>
public class PalOrmUnitOfWorkSurfaceTests
{
    [Fact]
    public void The_public_surface_never_exposes_the_managed_session_connection_or_transaction()
    {
        var unitOfWorkType = typeof(PalOrmUnitOfWork<PostgreSqlProvider>);
        var forbidden = new[]
        {
            typeof(DataSession<PostgreSqlProvider>),
            typeof(DbConnection),
            typeof(DbTransaction)
        };

        unitOfWorkType.GetProperty("Session", BindingFlags.Public | BindingFlags.Instance)
            .Should().BeNull("the raw managed session must stay inside the unit-of-work ownership boundary");

        unitOfWorkType.GetProperty("NativeTransaction", BindingFlags.Public | BindingFlags.Instance)
            .Should().BeNull("the native transaction stays on the controlled internal integration path");

        unitOfWorkType.GetProperty("ManagedTransactionHandle")!.PropertyType
            .Should().Be(typeof(object),
                "the public transaction handle is an opaque identity marker, never a typed native transaction");

        foreach (var property in unitOfWorkType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            forbidden.Should().NotContain(
                property.PropertyType,
                $"public property '{property.Name}' must not expose a native connection/transaction/session object");
        }

        foreach (var method in unitOfWorkType
                     .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                     .Where(method => !method.IsSpecialName))
        {
            forbidden.Should().NotContain(
                method.ReturnType,
                $"public method '{method.Name}' must not return a native connection/transaction/session object");

            foreach (var parameter in method.GetParameters())
            {
                forbidden.Should().NotContain(
                    parameter.ParameterType,
                    $"public method '{method.Name}' parameter '{parameter.Name}' must not accept a native resource object");
            }
        }

        var commandsType = typeof(IPalOrmUnitOfWorkCommands);
        foreach (var method in commandsType.GetMethods())
        {
            forbidden.Should().NotContain(
                method.ReturnType,
                $"restricted command '{method.Name}' must not return a native connection/transaction/session object");

            foreach (var parameter in method.GetParameters())
            {
                forbidden.Should().NotContain(
                    parameter.ParameterType,
                    $"restricted command '{method.Name}' parameter '{parameter.Name}' must not accept a native resource object");
            }
        }
    }
}
