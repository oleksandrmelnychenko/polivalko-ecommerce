using PoliValko.Catalog.Features.Console.Products;

namespace PoliValko.UnitTests;

public sealed class ConsoleCategoryFilterTests
{
    [Fact]
    public void ExpandCategoryIds_includes_root_children_and_grandchildren_without_unrelated_branches()
    {
        var root = Guid.NewGuid();
        var childA = Guid.NewGuid();
        var childB = Guid.NewGuid();
        var grandChild = Guid.NewGuid();
        var otherRoot = Guid.NewGuid();
        var otherChild = Guid.NewGuid();

        var tree = new (Guid Id, Guid? ParentId)[]
        {
            (root, null),
            (childA, root),
            (childB, root),
            (grandChild, childA),
            (otherRoot, null),
            (otherChild, otherRoot),
        };

        var fromRoot = ConsoleProductFilter.ExpandCategoryIds(root, tree);
        fromRoot.ShouldBe([root, childA, childB, grandChild], ignoreOrder: true);

        var fromLeaf = ConsoleProductFilter.ExpandCategoryIds(childB, tree);
        fromLeaf.ShouldBe([childB]);
    }

    [Fact]
    public void ExpandCategoryIds_handles_cycles_safely()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var cyclic = new (Guid Id, Guid? ParentId)[]
        {
            (a, b),
            (b, a),
        };

        var result = ConsoleProductFilter.ExpandCategoryIds(a, cyclic);
        result.ShouldBe([a, b], ignoreOrder: true);
    }
}
