using System;
using System.Collections.Generic;

namespace SeriesClient.Ai
{
    public enum MobAction
    {
        None,
        Patrol,
        Chase,
        Attack,
        Flee,
        Return,
        Dead,
    }

    /// <summary>
    /// 怪物行为的执行层：显式状态机。
    /// 状态少、迁移条件可枚举、状态可序列化，这是它能被存档和回放的前提。
    /// </summary>
    public sealed class FsmMob
    {
        public MobAction State;
        public float X;
        public float Hp;
        public float TargetX;
        public float SpawnX;
        public float StateTime;
        public const float AggroRange = 120f;
        public const float AttackRange = 25f;
        public const float Speed = 30f;

        public void Tick(float dt)
        {
            StateTime += dt;
            float dist = Math.Abs(TargetX - X);

            switch (State)
            {
                case MobAction.Patrol:
                    if (dist <= AggroRange) { Go(MobAction.Chase); break; }
                    X += Speed * dt;
                    if (StateTime > 2f) Go(MobAction.Patrol);
                    break;

                case MobAction.Chase:
                    if (Hp < 30f) { Go(MobAction.Flee); break; }
                    if (dist <= AttackRange) { Go(MobAction.Attack); break; }
                    X += (TargetX > X ? Speed : -Speed) * dt;
                    break;

                case MobAction.Attack:
                    if (Hp < 30f) { Go(MobAction.Flee); break; }
                    if (dist > AttackRange * 1.3f) { Go(MobAction.Chase); break; }
                    break;

                case MobAction.Flee:
                    X += (TargetX > X ? -Speed : Speed) * dt;
                    if (Hp > 50f) { Go(MobAction.Return); break; }
                    break;

                case MobAction.Return:
                    X += (SpawnX > X ? Speed : -Speed) * dt;
                    if (Math.Abs(SpawnX - X) < 2f) { Go(MobAction.Patrol); break; }
                    break;

                default:
                    if (dist <= AggroRange) Go(MobAction.Chase);
                    break;
            }
        }

        private void Go(MobAction next)
        {
            State = next;
            StateTime = 0f;
        }
    }

    public enum BtStatus { Success, Failure, Running }

    public sealed class BtContext
    {
        public float X;
        public float Hp;
        public float TargetX;
        public float SpawnX;
        public float Dt;
        public MobAction Out;
    }

    public abstract class BtNode
    {
        public abstract BtStatus Tick(BtContext c);
    }

    public sealed class BtSelector : BtNode
    {
        private readonly BtNode[] _children;
        public BtSelector(params BtNode[] children) { _children = children; }
        public override BtStatus Tick(BtContext c)
        {
            for (int i = 0; i < _children.Length; i++)
            {
                BtStatus s = _children[i].Tick(c);
                if (s != BtStatus.Failure) return s;
            }
            return BtStatus.Failure;
        }
    }

    public sealed class BtSequence : BtNode
    {
        private readonly BtNode[] _children;
        public BtSequence(params BtNode[] children) { _children = children; }
        public override BtStatus Tick(BtContext c)
        {
            for (int i = 0; i < _children.Length; i++)
            {
                if (_children[i].Tick(c) == BtStatus.Failure) return BtStatus.Failure;
            }
            return BtStatus.Success;
        }
    }

    public sealed class BtCondition : BtNode
    {
        private readonly Func<BtContext, bool> _pred;
        public BtCondition(Func<BtContext, bool> pred) { _pred = pred; }
        public override BtStatus Tick(BtContext c) { return _pred(c) ? BtStatus.Success : BtStatus.Failure; }
    }

    public sealed class BtAction : BtNode
    {
        private readonly Action<BtContext> _act;
        public BtAction(Action<BtContext> act) { _act = act; }
        public override BtStatus Tick(BtContext c) { _act(c); return BtStatus.Success; }
    }

    /// <summary>行为树版怪物：同一套阈值，交给节点组合决定优先级。</summary>
    public sealed class BtMob
    {
        public float X;
        public float Hp;
        public float TargetX;
        public float SpawnX;
        public BtContext Ctx = new BtContext();
        private int _decisionCountdown;
        public MobAction Cached = MobAction.None;

        public const float AggroRange = FsmMob.AggroRange;
        public const float AttackRange = FsmMob.AttackRange;
        public const float Speed = FsmMob.Speed;

        public static readonly BtNode Tree = BuildTree();
        private static BtNode BuildTree()
        {
            return new BtSelector(
                new BtSequence(
                    new BtCondition(delegate(BtContext c) { return c.Hp < 30f; }),
                    new BtAction(delegate(BtContext c) { c.Out = MobAction.Flee; })),
                new BtSequence(
                    new BtCondition(delegate(BtContext c) { return Math.Abs(c.TargetX - c.X) <= AttackRange; }),
                    new BtAction(delegate(BtContext c) { c.Out = MobAction.Attack; })),
                new BtSequence(
                    new BtCondition(delegate(BtContext c) { return Math.Abs(c.TargetX - c.X) <= AggroRange; }),
                    new BtAction(delegate(BtContext c) { c.Out = MobAction.Chase; })),
                new BtAction(delegate(BtContext c) { c.Out = MobAction.Patrol; }));
        }

        /// <summary>每个 tick 都跑整棵树——这是要避免的写法。</summary>
        public void TickEveryFrame(float dt)
        {
            Ctx.X = X; Ctx.Hp = Hp; Ctx.TargetX = TargetX; Ctx.SpawnX = SpawnX; Ctx.Dt = dt;
            Tree.Tick(Ctx);
            Apply(Ctx.Out, dt);
        }

        /// <summary>决策节流：每 interval 秒跑一次树，其余帧执行上次意图。</summary>
        public void TickThrottled(float dt, float interval)
        {
            _decisionCountdown--;
            if (_decisionCountdown <= 0)
            {
                Ctx.X = X; Ctx.Hp = Hp; Ctx.TargetX = TargetX; Ctx.SpawnX = SpawnX; Ctx.Dt = dt;
                Tree.Tick(Ctx);
                Cached = Ctx.Out;
                _decisionCountdown = (int)Math.Max(1, interval / dt);
            }
            Apply(Cached, dt);
        }

        private void Apply(MobAction action, float dt)
        {
            float dist = Math.Abs(TargetX - X);
            if (action == MobAction.Chase) X += (TargetX > X ? Speed : -Speed) * dt;
            else if (action == MobAction.Flee) X += (TargetX > X ? -Speed : Speed) * dt;
            else if (action == MobAction.Patrol) X += Speed * dt;
            else if (action == MobAction.Return && dist >= 0f) X += (SpawnX > X ? Speed : -Speed) * dt;
        }
    }
}
