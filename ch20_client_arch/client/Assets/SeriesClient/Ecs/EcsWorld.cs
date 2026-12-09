using System;
using System.Collections.Generic;

namespace SeriesClient.Ecs
{
    /// <summary>
    /// 客户端 ECS 的 SoA 数据布局：按组件存数组，系统按索引顺序遍历。
    /// 对照组是 OO 写法：每个实体一个 class，字段散落在托管堆对象里。
    /// </summary>
    public sealed class SoaWorld
    {
        private float[] _px, _py, _pz;
        private float[] _vx, _vy, _vz;
        private float[] _hp, _hpMax;
        private bool[] _alive;
        private int _count;
        private int _cap;

        public SoaWorld(int capacity)
        {
            _cap = capacity;
            _px = new float[capacity]; _py = new float[capacity]; _pz = new float[capacity];
            _vx = new float[capacity]; _vy = new float[capacity]; _vz = new float[capacity];
            _hp = new float[capacity]; _hpMax = new float[capacity];
            _alive = new bool[capacity];
        }

        public int Count { get { return _count; } }

        public int Create(float x, float y, float z, float vx, float vy, float vz, float hp)
        {
            int i = _count++;
            _px[i] = x; _py[i] = y; _pz[i] = z;
            _vx[i] = vx; _vy[i] = vy; _vz[i] = vz;
            _hp[i] = hp; _hpMax[i] = hp;
            _alive[i] = true;
            return i;
        }

        public void Tick(float dt)
        {
            for (int i = 0; i < _count; i++)
            {
                if (!_alive[i]) continue;
                _px[i] += _vx[i] * dt;
                _py[i] += _vy[i] * dt;
                _pz[i] += _vz[i] * dt;
                if (_hp[i] < _hpMax[i])
                {
                    _hp[i] += 2f * dt;
                    if (_hp[i] > _hpMax[i]) _hp[i] = _hpMax[i];
                }
            }
        }

        public void DamageAll(float dmg)
        {
            for (int i = 0; i < _count; i++)
            {
                if (!_alive[i]) continue;
                _hp[i] -= dmg;
                if (_hp[i] <= 0f) _alive[i] = false;
            }
        }

        public int AliveCount()
        {
            int n = 0;
            for (int i = 0; i < _count; i++) if (_alive[i]) n++;
            return n;
        }
    }

    public sealed class OoEntity
    {
        public float X, Y, Z;
        public float Vx, Vy, Vz;
        public float Hp, HpMax;
        public bool Alive = true;
    }

    public sealed class OoWorld
    {
        private readonly List<OoEntity> _items = new List<OoEntity>();

        public int Count { get { return _items.Count; } }

        public OoEntity Create(float x, float y, float z, float vx, float vy, float vz, float hp)
        {
            OoEntity e = new OoEntity();
            e.X = x; e.Y = y; e.Z = z;
            e.Vx = vx; e.Vy = vy; e.Vz = vz;
            e.Hp = hp; e.HpMax = hp;
            _items.Add(e);
            return e;
        }

        public void Tick(float dt)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                OoEntity e = _items[i];
                if (!e.Alive) continue;
                e.X += e.Vx * dt;
                e.Y += e.Vy * dt;
                e.Z += e.Vz * dt;
                if (e.Hp < e.HpMax)
                {
                    e.Hp += 2f * dt;
                    if (e.Hp > e.HpMax) e.Hp = e.HpMax;
                }
            }
        }

        public void DamageAll(float dmg)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                OoEntity e = _items[i];
                if (!e.Alive) continue;
                e.Hp -= dmg;
                if (e.Hp <= 0f) e.Alive = false;
            }
        }

        public int AliveCount()
        {
            int n = 0;
            for (int i = 0; i < _items.Count; i++) if (_items[i].Alive) n++;
            return n;
        }
    }
}
