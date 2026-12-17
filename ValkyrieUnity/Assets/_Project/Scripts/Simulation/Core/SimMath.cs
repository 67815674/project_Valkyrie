using System;

namespace Valkyrie.Simulation.Core
{
    public struct SimVec3 : IEquatable<SimVec3>
    {
        public float X;
        public float Y;
        public float Z;

        public static readonly SimVec3 Zero = new SimVec3(0f, 0f, 0f);
        public static readonly SimVec3 Forward = new SimVec3(0f, 0f, 1f);

        public SimVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);

        public SimVec3 Normalized
        {
            get
            {
                float mag = Magnitude;
                return mag > 1e-5f ? new SimVec3(X / mag, Y / mag, Z / mag) : Zero;
            }
        }

        public SimVec3 FlatNormalized
        {
            get
            {
                float sqr = X * X + Z * Z;
                if (sqr <= 1e-10f) return Forward;
                float mag = (float)Math.Sqrt(sqr);
                return new SimVec3(X / mag, 0f, Z / mag);
            }
        }

        public static SimVec3 operator +(SimVec3 a, SimVec3 b) => new SimVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static SimVec3 operator -(SimVec3 a, SimVec3 b) => new SimVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static SimVec3 operator *(SimVec3 a, float s) => new SimVec3(a.X * s, a.Y * s, a.Z * s);

        public static float Dot(SimVec3 a, SimVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static float Distance(SimVec3 a, SimVec3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static float FlatDistance(SimVec3 a, SimVec3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        public static SimVec3 Lerp(SimVec3 a, SimVec3 b, float t)
        {
            t = SimMath.Clamp01(t);
            return new SimVec3(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t
            );
        }

        public bool Equals(SimVec3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is SimVec3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X:F2}, {Y:F2}, {Z:F2})";
    }

    public static class SimMath
    {
        public static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public static float Clamp01(float value) => Clamp(value, 0f, 1f);

        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        public static int PopCount(ulong value)
        {
            int count = 0;
            while (value != 0UL)
            {
                value &= value - 1UL;
                count++;
            }
            return count;
        }
    }

    /// <summary>
    /// Deterministic Xorshift32 PRNG for reproducible simulation and headless batch testing.
    /// </summary>
    public sealed class DeterministicRng
    {
        private uint _state;

        public DeterministicRng(int seed)
        {
            _state = seed == 0 ? 0x6D2B79F5u : unchecked((uint)seed);
        }

        public uint NextUInt()
        {
            uint x = _state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _state = x;
            return x;
        }

        public float NextFloat01()
        {
            return (NextUInt() & 0x00FFFFFFu) / 16777216f;
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            uint range = (uint)(maxExclusive - minInclusive);
            return minInclusive + (int)(NextUInt() % range);
        }
    }
}
