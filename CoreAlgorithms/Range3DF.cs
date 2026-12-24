using System;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Axis-aligned floating-point bounds in a Canvas-local coordinate space.</summary>
    /// <remarks>Extents are half-sizes along each axis.</remarks>
    [Serializable]
    public struct Range3DF
    {
        public Vector3 center;
        public Vector3 extents;

        /// <summary>Creates bounds from a center point and half-size extents.</summary>
        public Range3DF(Vector3 center, Vector3 extents)
        {
            this.center = center;
            this.extents = extents;
        }

        /// <summary>Expands the bounds equally along each axis by distance.</summary>
        public void Extend(float distance)
        {
            extents += Vector3.one * distance;
        }

        /// <summary>Shrinks the bounds equally along each axis by distance.</summary>
        public void Shrink(float distance)
        {
            extents -= Vector3.one * distance;
        }

        /// <summary>Center on X.</summary>
        public float centerX => center.x;
        /// <summary>Center on Y.</summary>
        public float centerY => center.y;
        /// <summary>Center on Z.</summary>
        public float centerZ => center.z;
        /// <summary>Full size on X.</summary>
        public float width => extents.x * 2f;
        /// <summary>Full size on Y.</summary>
        public float height => extents.y * 2f;
        /// <summary>Full size on Z.</summary>
        public float depth => extents.z * 2f;
        /// <summary>Product of width, height, and depth.</summary>
        public float volume => width * height * depth;
        /// <summary>Twice the sum of pairwise dimension products.</summary>
        public float area => 2f * (width * height + width * depth + height * depth);
        /// <summary>Four times the sum of width, height, and depth.</summary>
        public float perimeter => 4f * (width + height + depth);

        /// <summary>Returns whether a point lies within the bounds.</summary>
        public bool Contains(float x, float y, float z)
        {
            return Mathf.Abs(x - center.x) <= extents.x &&
                   Mathf.Abs(y - center.y) <= extents.y &&
                   Mathf.Abs(z - center.z) <= extents.z;
        }

        /// <summary>Returns whether a tuple point lies within the bounds.</summary>
        public bool Contains((float x, float y, float z) point) => Contains(point.x, point.y, point.z);

        /// <summary>Returns whether a Canvas-local point lies within the bounds.</summary>
        public bool Contains(Vector3 point) => Contains(point.x, point.y, point.z);

        /// <summary>Formats the center and extents.</summary>
        public override string ToString()
        {
            return $"Center={center}; Extents={extents}";
        }
    }
}
