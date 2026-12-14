using UnityEngine;

namespace DungeonTower.UI
{
    /// <summary>A jagged line between two points, for chain abilities.</summary>
    public sealed class ChainArc : MonoBehaviour
    {
        [SerializeField] private LineRenderer _line;
        [SerializeField, Min(2)] private int _segments = 8;
        [SerializeField, Min(0f)] private float _jitter = 0.15f;

        public void Show(Vector3 a, Vector3 b)
        {
            _line.positionCount = _segments + 1;
            var side = Vector3.Cross(b - a, Vector3.forward).normalized;
            for (int i = 0; i <= _segments; i++)
            {
                var point = Vector3.Lerp(a, b, i / (float)_segments);
                if (i > 0 && i < _segments) point += side * Random.Range(-_jitter, _jitter);
                _line.SetPosition(i, point);
            }
        }
    }
}
