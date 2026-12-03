namespace AutoGameAssistant.Core.Runtime;

// 方向向量归一化到[-1,1]，Dx>0目标在右，Dy>0目标在下，落死区时输出0
public readonly record struct ServoCommand(double Dx, double Dy, bool InDeadzone);

// 视觉伺服的P环节:质心偏离中心的误差映射成方向，进中心死区即停
public sealed class ServoController
{
    private readonly double _gain;
    private readonly double _deadzonePct;

    public ServoController(double gain = 1.0, double deadzonePct = 0.05)
    {
        _gain = Math.Max(0, gain);
        _deadzonePct = Math.Clamp(deadzonePct, 0, 1);
    }

    // 观测层给出的质心已按帧宽高归一到0~1，这里等价于以1×1帧调用Steer
    public ServoCommand SteerNormalized(double centroidX, double centroidY) =>
        Steer(centroidX, centroidY, 1, 1);

    public ServoCommand Steer(double centroidX, double centroidY, int width, int height)
    {
        if (width <= 0 || height <= 0) { return new ServoCommand(0, 0, true); }

        double halfW = width / 2.0;
        double halfH = height / 2.0;
        double ex = (centroidX - halfW) / halfW;
        double ey = (centroidY - halfH) / halfH;

        if (Math.Abs(ex) <= _deadzonePct && Math.Abs(ey) <= _deadzonePct)
        {
            return new ServoCommand(0, 0, true);
        }

        return new ServoCommand(
            Math.Clamp(ex * _gain, -1, 1),
            Math.Clamp(ey * _gain, -1, 1),
            false);
    }
}
