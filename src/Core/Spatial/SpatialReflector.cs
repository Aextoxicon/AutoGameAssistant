namespace AutoGameAssistant.Core.Spatial;

public sealed record ReflectOptions(
    int StallTicks = 6,
    int YawTicks = 5,
    double YawTolDeg = 25,
    double ArrivePx = 10,
    int LostTicks = 8);

public sealed record ReflectVerdict(string Status, string Message);

// 纯状态机，喂连续读数出监督判词，不碰窗口不碰输入
public sealed class SpatialReflector
{
    private readonly ReflectOptions _o;
    private double _bestAlong = double.MaxValue;
    private int _stall;
    private int _yaw;
    private int _lost;

    public SpatialReflector(ReflectOptions? options = null) => _o = options ?? new ReflectOptions();

    public ReflectVerdict Update(SpatialReading? reading)
    {
        if (reading is null || reading.Bearing is null)
        {
            _lost++;
            _stall = 0;
            _yaw = 0;
            if (_lost >= _o.LostTicks)
            {
                _lost = 0;
                return Say("lost", $"目标丢失{_o.LostTicks}拍，按V重新追踪或走近让标记进小地图");
            }
            return Say("ok", "目标暂不可见");
        }
        _lost = 0;

        double along = reading.AlongPx;
        double lat = reading.LateralPx ?? 0;
        if (along >= 0 && along <= _o.ArrivePx && Math.Abs(lat) <= _o.ArrivePx * 2)
        {
            _stall = 0;
            _yaw = 0;
            _bestAlong = along;
            return Say("arrived", $"到达目标 along={along:0} lat={lat:0}");
        }

        double err = reading.Err ?? 0;
        if (Math.Abs(err) > _o.YawTolDeg)
        {
            _yaw++;
            if (_yaw >= _o.YawTicks)
            {
                _yaw = 0;
                return Say("yawed", $"偏航{err:0}°持续{_o.YawTicks}拍，朝bearing={reading.Bearing:0}°转");
            }
        }
        else
        {
            _yaw = 0;
        }

        if (along < _bestAlong - 2)
        {
            _bestAlong = along;
            _stall = 0;
        }
        else
        {
            _stall++;
            if (_stall >= _o.StallTicks)
            {
                _stall = 0;
                _bestAlong = double.MaxValue;
                return Say("stalled", $"停滞{_o.StallTicks}拍 along={along:0} 前方{reading.BlockedBy}({reading.ClearancePx}px) 空向{reading.OpenDirDeg:0}°可绕");
            }
        }

        return Say("ok", $"along={along:0} err={err:0}°");
    }

    private ReflectVerdict Say(string status, string message)
    {
        return new ReflectVerdict(status, message);
    }
}
