// Minimal Unity value types, so mixing them with System.Numerics types is a visible error. Members beyond these are
// unresolved on purpose (their errors name UnityEngine and are filtered).
namespace UnityEngine
{
    public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public Vector3(float x, float y) { this.x = x; this.y = y; z = 0; }
        public static Vector3 zero => default; public static Vector3 one => default; public static Vector3 up => default; public static Vector3 forward => default; public static Vector3 right => default;
        public float sqrMagnitude => 0; public float magnitude => 0; public Vector3 normalized => this;
        public static Vector3 operator +(Vector3 a, Vector3 b) => a; public static Vector3 operator -(Vector3 a, Vector3 b) => a; public static Vector3 operator -(Vector3 a) => a;
        public static Vector3 operator *(Vector3 a, float b) => a; public static Vector3 operator *(float b, Vector3 a) => a; public static Vector3 operator /(Vector3 a, float b) => a;
        public static bool operator ==(Vector3 a, Vector3 b) => true; public static bool operator !=(Vector3 a, Vector3 b) => false;
        public override bool Equals(object o) => true; public override int GetHashCode() => 0;
        public static Vector3 Max(Vector3 a, Vector3 b) => a; public static Vector3 Min(Vector3 a, Vector3 b) => a; public static float Dot(Vector3 a, Vector3 b) => 0; public static Vector3 Cross(Vector3 a, Vector3 b) => a;
        public static float Distance(Vector3 a, Vector3 b) => 0; public static Vector3 Normalize(Vector3 a) => a; public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a; public static Vector3 Scale(Vector3 a, Vector3 b) => a;
        public float this[int i] { get => 0; set { } }
        public static implicit operator Vector3(Vector2 v) => default; public static implicit operator Vector2(Vector3 v) => default;
    }
    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public Vector4(float x, float y, float z) { this.x = x; this.y = y; this.z = z; w = 0; }
        public Vector4(float x, float y) { this.x = x; this.y = y; z = 0; w = 0; }
        public static Vector4 zero => default; public static Vector4 one => default;
        public static implicit operator Vector4(Vector3 v) => default; public static implicit operator Vector3(Vector4 v) => default; public static implicit operator Vector4(Vector2 v) => default; public static implicit operator Vector2(Vector4 v) => default;
        public static Vector4 operator *(Vector4 a, float b) => a; public static Vector4 operator +(Vector4 a, Vector4 b) => a; public static Vector4 operator -(Vector4 a, Vector4 b) => a; public static Vector4 operator /(Vector4 a, float b) => a;
        public static bool operator ==(Vector4 a, Vector4 b) => true; public static bool operator !=(Vector4 a, Vector4 b) => false;
        public override bool Equals(object o) => true; public override int GetHashCode() => 0;
        public float this[int i] { get => 0; set { } }
    }
}
