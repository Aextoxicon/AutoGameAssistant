using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Exec.Ocr;

public static class OcrSourceFactory
{
    public static IOcrSource Create(GameConfig? config = null) =>
        config?.CoordinateTable.Ocr.Engine == "winocr" ? new RealOcrSource() : new SimdOcrSource();
}
