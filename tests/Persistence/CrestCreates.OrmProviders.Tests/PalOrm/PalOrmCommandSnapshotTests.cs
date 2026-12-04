using System;
using System.Threading;
using CrestCreates.Data.PalORM.UnitOfWork;
using FluentAssertions;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// 受限命令面快照契约（Issue #197 P2 / R4 修订）：
/// 校验与执行共用同一份固化命令——可变的 <see cref="FormattableString"/> 实现
/// 无法在两次读取之间切换文本。
/// </summary>
public class PalOrmCommandSnapshotTests
{
    [Fact]
    public void Capture_freezes_the_first_read_of_a_mutating_command()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        FormattableString first = $"INSERT INTO probe (id) VALUES ({firstId})";
        FormattableString second = $"INSERT INTO probe (id) VALUES ({secondId}); COMMIT";
        var mutating = new MutatingFormattableString(first, second);

        var snapshot = PalOrmCommandSnapshot.Capture(mutating);

        snapshot.Format.Should().Be(first.Format, "the snapshot must freeze the first (validated) read");
        snapshot.ArgumentCount.Should().Be(first.ArgumentCount);
        snapshot.GetArgument(0).Should().Be(firstId);
        mutating.Format.Should().Be(second.Format, "the original object keeps evolving after the capture");
        snapshot.Format.Should().Be(first.Format, "the snapshot must stay stable across repeated reads");
        snapshot.GetArgument(0).Should().Be(firstId, "captured arguments must not be re-read from the original object");
    }

    [Fact]
    public void Capture_does_not_change_an_ordinary_command()
    {
        var id = Guid.NewGuid();
        FormattableString command = $"INSERT INTO probe (id, note) VALUES ({id}, {"plain"})";

        var snapshot = PalOrmCommandSnapshot.Capture(command);

        snapshot.Format.Should().Be(command.Format);
        snapshot.ArgumentCount.Should().Be(2);
        snapshot.GetArgument(0).Should().Be(id);
        snapshot.GetArgument(1).Should().Be("plain");
    }

    private sealed class MutatingFormattableString : FormattableString
    {
        private readonly FormattableString _first;
        private readonly FormattableString _second;
        private int _formatReads;

        public MutatingFormattableString(FormattableString first, FormattableString second)
        {
            _first = first;
            _second = second;
        }

        public override string Format
            => Interlocked.Increment(ref _formatReads) == 1 ? _first.Format : _second.Format;

        public override int ArgumentCount => _first.ArgumentCount;

        public override object? GetArgument(int index) => _first.GetArgument(index);

        public override object?[] GetArguments() => _first.GetArguments();

        public override string ToString(IFormatProvider? formatProvider)
            => string.Format(formatProvider, Format, GetArguments());
    }
}
