using AutoGameAssistant.Contracts;
using AutoGameAssistant.Core.Config;
using AutoGameAssistant.Core.Model;

namespace AutoGameAssistant.Core.Runtime;

// 传感器健康位：捕获与OCR不可用时立即挂起，不参与gap计数
// gap是画面待定（该升级VLM），健康位是设备坏了（升级也没用），两者不能共用一套计数
public static class HealthGate
{
    public const string CaptureLost = FailureCodes.CaptureLost;
    public const string OcrUnavailable = FailureCodes.OcrUnavailable;

    public const string CaptureSignal = "capture_ok";
    public const string OcrSignal = "ocr_ok";

    // 没画面就谈不上OCR，同时报两张病只落最上游那张
    // 只认Fail，Warn与缺失一律放行，假帧源没有ocr_ok也不该被拦
    public static string? Check(IReadOnlyList<Observation> observations)
    {
        bool captureFailed = false;
        bool ocrFailed = false;
        foreach (Observation item in observations)
        {
            if (item.Tri != State.Fail) { continue; }

            if (item.SignalId.Equals(CaptureSignal, StringComparison.Ordinal))
            {
                captureFailed = true;
            }
            else if (item.SignalId.Equals(OcrSignal, StringComparison.Ordinal))
            {
                ocrFailed = true;
            }
        }

        if (captureFailed) { return CaptureLost; }
        return ocrFailed ? OcrUnavailable : null;
    }
}
