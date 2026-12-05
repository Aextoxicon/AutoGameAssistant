#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>

#include <cstdint>
#include <cstring>

extern "C"
{
    __declspec(dllexport) int aga_vision_version(char* out, int cap)
    {
        const char* v = CV_VERSION;
        int n = static_cast<int>(std::strlen(v));
        if (!out || cap <= 0) { return n + 1; }
        int copy = n < cap - 1 ? n : cap - 1;
        std::memcpy(out, v, static_cast<size_t>(copy));
        out[copy] = '\0';
        return copy;
    }

    __declspec(dllexport) int aga_vision_gray_resize(
        const uint8_t* bgra, int w, int h, int stride,
        int out_w, int out_h, uint8_t* out_gray)
    {
        if (!bgra || !out_gray || w <= 0 || h <= 0 || stride < w * 4 || out_w <= 0 || out_h <= 0) { return 0; }
        try
        {
            cv::Mat src(h, w, CV_8UC4, const_cast<uint8_t*>(bgra), static_cast<size_t>(stride));
            cv::Mat gray;
            cv::Mat dst;
            cv::cvtColor(src, gray, cv::COLOR_BGRA2GRAY);
            cv::resize(gray, dst, cv::Size(out_w, out_h), 0, 0, cv::INTER_AREA);
            std::memcpy(out_gray, dst.data, static_cast<size_t>(out_w) * out_h);
            return 1;
        }
        catch (...) { return 0; }
    }
}
