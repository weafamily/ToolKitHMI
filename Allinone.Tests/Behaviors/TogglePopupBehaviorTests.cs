using System.Threading.Tasks;
using System.Windows.Controls;
using Allinone.Behaviors;
using Allinone.Tests.TestInfrastructure;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Behaviors
{
    [Collection("WpfDispatcher")]
    public class TogglePopupBehaviorTests
    {
        // IsWithin 是“点击位置是否属于触发按钮/浮层内容”的判定基础：
        // 浮层内部点击必须保持展开（多选），触发按钮交给 Click 取反，其它区域收起。
        [Fact]
        public async Task IsWithin_DescendantOfRoot_ReturnsTrue()
        {
            var result = await DispatcherHelper.InvokeAsync(() =>
            {
                var root = new Border();
                var child = new TextBlock();
                root.Child = child;

                return TogglePopupBehavior.IsWithin(child, root);
            });

            result.Should().BeTrue();
        }

        [Fact]
        public async Task IsWithin_RootItself_ReturnsTrue()
        {
            var result = await DispatcherHelper.InvokeAsync(() =>
            {
                var root = new StackPanel();
                return TogglePopupBehavior.IsWithin(root, root);
            });

            result.Should().BeTrue();
        }

        [Fact]
        public async Task IsWithin_OtherVisualTree_ReturnsFalse()
        {
            var result = await DispatcherHelper.InvokeAsync(() =>
            {
                var root = new Border { Child = new TextBlock() };
                var other = new Border { Child = new TextBlock() };

                return TogglePopupBehavior.IsWithin(other.Child, root);
            });

            result.Should().BeFalse();
        }

        [Fact]
        public async Task IsWithin_NullNode_ReturnsFalse()
        {
            var result = await DispatcherHelper.InvokeAsync(() => TogglePopupBehavior.IsWithin(null, new Border()));

            result.Should().BeFalse();
        }
    }
}
