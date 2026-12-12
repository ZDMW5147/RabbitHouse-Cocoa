namespace Cocoa.Core;

/// <summary>Looks for repeated fast reversals of the cursor while the pet is held.</summary>
internal sealed class DragShakeDetector
{
    private Vec _lastCursor, _strokeDirection;
    private double _time, _sinceMove, _strokeLength, _firstReversal;
    private int _reversals;

    public void Reset(Vec cursor)
    {
        _lastCursor = cursor;
        _time = 0;
        _sinceMove = 0;
        ClearStrokes();
    }

    public bool Sample(Vec cursor, double elapsed, double dpiScale)
    {
        _time += elapsed;
        _sinceMove += elapsed;
        var delta = cursor - _lastCursor;
        var pixels = cursor.Distance(_lastCursor);
        var distance = pixels / Math.Max(.5, dpiScale);

        if (_sinceMove > .24) ClearStrokes();
        if (distance < 2) return false;
        _lastCursor = cursor;
        double interval = _sinceMove;
        _sinceMove = 0;
        if (interval > .24 || distance / interval < 460)
        {
            ClearStrokes();
            return false;
        }

        var direction = new Vec(delta.X / pixels, delta.Y / pixels);
        double alignment = _strokeDirection.X * direction.X + _strokeDirection.Y * direction.Y;
        if (_strokeLength > 0 && alignment < -.65)
        {
            if (_strokeLength < 24) _reversals = 0;
            else
            {
                if (_reversals == 0 || _time - _firstReversal > .95)
                {
                    _firstReversal = _time;
                    _reversals = 0;
                }
                _reversals++;
            }
            _strokeLength = 0;
        }
        else if (_strokeLength > 0 && alignment < .25)
        {
            ClearStrokes();
        }

        _strokeLength += distance;
        _strokeDirection = direction;
        return _reversals >= 3 && _time - _firstReversal <= .95 && _strokeLength >= 24;
    }

    private void ClearStrokes()
    {
        _strokeLength = 0;
        _reversals = 0;
    }
}
