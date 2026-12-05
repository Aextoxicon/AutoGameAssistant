using AutoGameAssistant.Contracts;

namespace AutoGameAssistant.Core.Exec.Ocr;

public static class OcrSourceFactory
{
    public static IOcrSource Create(GameConfig? _ = null) => new SimdOcrSource();
}
