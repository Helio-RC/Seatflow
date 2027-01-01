using SeatFlow.Core.DomainServices;

namespace SeatFlow.Core.Strategies
{
    /// <summary>
    /// 依赖策略的共享桌组状态。默认使用兼容旧调用的均匀桌组，管线执行前由应用层注入会场的实际桌组。
    /// </summary>
    public abstract class DeskGroupingAwareStrategy
    {
        private GridDeskGrouping _deskGrouping = GridDeskGrouping.UnboundedUniform(2);

        /// <summary>当前策略使用的实际桌组。</summary>
        protected GridDeskGrouping DeskGrouping => _deskGrouping;

        /// <summary>同步会场实际桌组，用于同桌判定。</summary>
        public virtual void SetDeskGrouping(GridDeskGrouping grouping)
        {
            ArgumentNullException.ThrowIfNull(grouping);
            _deskGrouping = grouping;
        }

        /// <summary>兼容旧调用：按均匀每桌列数构造桌组。新流程应调用 <see cref="SetDeskGrouping"/>。</summary>
        public virtual void SetSeatsPerDesk(int count)
            => _deskGrouping = GridDeskGrouping.UnboundedUniform(Math.Max(1, count));
    }
}
