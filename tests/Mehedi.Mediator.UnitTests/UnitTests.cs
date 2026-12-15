namespace Mehedi.Mediator.UnitTests;

public sealed class UnitTests
{
    [Fact]
    public void All_units_are_equal()
    {
        var a = Unit.Value;
        var b = default(Unit);

        Assert.True(a == b);
        Assert.False(a != b);
        Assert.True(a.Equals(b));
        Assert.True(a.Equals((object)b));
        Assert.False(a.Equals(new object()));
        Assert.Equal(0, a.CompareTo(b));
        Assert.Equal(0, a.GetHashCode());
        Assert.Equal("()", a.ToString());
        Assert.True(a <= b && a >= b && !(a < b) && !(a > b));
    }

    [Fact]
    public async Task Cached_task_is_completed_with_Unit()
    {
        Assert.True(Unit.Task.IsCompletedSuccessfully);
        Assert.Equal(Unit.Value, await Unit.Task);
        Assert.Same(Unit.Task, Unit.Task);
    }
}
