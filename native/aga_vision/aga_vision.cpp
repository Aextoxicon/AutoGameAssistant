#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <vector>

struct VisionComponent
{
    double cx;
    double cy;
    int area;
    int minX;
    int minY;
    int maxX;
    int maxY;
};

static_assert(sizeof(VisionComponent) == 40, "VisionComponent must match C# layout");

// 与 C# 侧 AgaVisionStatus 常量保持一致:负数=错误,0=未找到,正数=成功
// components 成功时返回组件数 N(>=1,落在 SUCCESS 正数区间);其余布尔函数返回 SUCCESS=1
enum AgaVisionStatus
{
    AGA_VISION_ERROR = -1,
    AGA_VISION_INVALID_ARGUMENT = -2,
    AGA_VISION_INVALID_IMAGE = -3,
    AGA_VISION_SUCCESS = 1,
    AGA_VISION_NOT_FOUND = 0
};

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
        if (!bgra || !out_gray || w <= 0 || h <= 0 || stride < static_cast<size_t>(w) * 4 || out_w <= 0 || out_h <= 0)
        {
            return AGA_VISION_INVALID_ARGUMENT;
        }
        try
        {
            cv::Mat src(h, w, CV_8UC4, const_cast<uint8_t*>(bgra), static_cast<size_t>(stride));
            cv::Mat gray;
            cv::Mat dst;
            cv::cvtColor(src, gray, cv::COLOR_BGRA2GRAY);
            cv::resize(gray, dst, cv::Size(out_w, out_h), 0, 0, cv::INTER_AREA);
            std::memcpy(out_gray, dst.data, static_cast<size_t>(out_w) * out_h);
            return AGA_VISION_SUCCESS;
        }
        catch (...) { return AGA_VISION_ERROR; }
    }

    __declspec(dllexport) int aga_vision_components(
        const uint8_t* bgra, int w, int h, int stride,
        int roiX, int roiY, int roiW, int roiH,
        double hMin, double hMax, double sMin, double sMax, double vMin, double vMax,
        int minArea, int maxOut, VisionComponent* out)
    {
        if (!bgra || !out || w <= 0 || h <= 0 || stride < static_cast<size_t>(w) * 4 || maxOut <= 0)
        {
            return AGA_VISION_INVALID_ARGUMENT;
        }
        int x0 = std::max(0, roiX);
        int y0 = std::max(0, roiY);
        int x1 = std::min(w, roiX + roiW);
        int y1 = std::min(h, roiY + roiH);
        if (x1 <= x0 || y1 <= y0) { return AGA_VISION_INVALID_ARGUMENT; }

        try
        {
            cv::Mat src(y1 - y0, x1 - x0, CV_8UC4,
                        const_cast<uint8_t*>(bgra + static_cast<size_t>(y0) * stride + static_cast<size_t>(x0) * 4),
                        static_cast<size_t>(stride));
            cv::Mat bgr;
            cv::Mat hsv;
            cv::cvtColor(src, bgr, cv::COLOR_BGRA2BGR);
            cv::cvtColor(bgr, hsv, cv::COLOR_BGR2HSV);
            cv::Mat mask;
            if (hMin <= hMax)
            {
                cv::inRange(hsv, cv::Scalar(hMin, sMin, vMin), cv::Scalar(hMax, sMax, vMax), mask);
            }
            else
            {
                cv::Mat a, b;
                cv::inRange(hsv, cv::Scalar(hMin, sMin, vMin), cv::Scalar(179, sMax, vMax), a);
                cv::inRange(hsv, cv::Scalar(0, sMin, vMin), cv::Scalar(hMax, sMax, vMax), b);
                cv::bitwise_or(a, b, mask);
            }

            cv::Mat labels, stats, centroids;
            int n = cv::connectedComponentsWithStats(mask, labels, stats, centroids, 4);
            std::vector<VisionComponent> found;
            found.reserve(n > 0 ? n - 1 : 0);
            for (int i = 1; i < n; i++)
            {
                int area = stats.at<int>(i, cv::CC_STAT_AREA);
                if (area < minArea) { continue; }
                VisionComponent c{};
                c.cx = centroids.at<double>(i, 0) + x0;
                c.cy = centroids.at<double>(i, 1) + y0;
                c.area = area;
                c.minX = stats.at<int>(i, cv::CC_STAT_LEFT) + x0;
                c.minY = stats.at<int>(i, cv::CC_STAT_TOP) + y0;
                c.maxX = c.minX + stats.at<int>(i, cv::CC_STAT_WIDTH) - 1;
                c.maxY = c.minY + stats.at<int>(i, cv::CC_STAT_HEIGHT) - 1;
                found.push_back(c);
            }
            std::sort(found.begin(), found.end(), [](const VisionComponent& a, const VisionComponent& b) {
                return a.area > b.area;
            });
            int k = std::min(static_cast<int>(found.size()), maxOut);
            if (k <= 0) { return AGA_VISION_NOT_FOUND; }
            std::memcpy(out, found.data(), static_cast<size_t>(k) * sizeof(VisionComponent));
            return k;
        }
        catch (...) { return AGA_VISION_ERROR; }
    }

    __declspec(dllexport) int aga_vision_match(
        const uint8_t* bgra, int w, int h, int stride,
        const uint8_t* templGray, int tw, int th,
        int roiX, int roiY, int roiW, int roiH,
        double minScore, double* outCx, double* outCy, double* outScore)
    {
        if (!bgra || !templGray || !outCx || !outCy || !outScore ||
            w <= 0 || h <= 0 || stride < static_cast<size_t>(w) * 4 || tw <= 0 || th <= 0 || tw > w || th > h)
        {
            return AGA_VISION_INVALID_ARGUMENT;
        }
        int x0 = std::max(0, roiX);
        int y0 = std::max(0, roiY);
        int x1 = std::min(w, roiX + roiW);
        int y1 = std::min(h, roiY + roiH);
        if (x1 - x0 < tw || y1 - y0 < th) { return AGA_VISION_INVALID_ARGUMENT; }

        try
        {
            cv::Mat src(y1 - y0, x1 - x0, CV_8UC4,
                        const_cast<uint8_t*>(bgra + static_cast<size_t>(y0) * stride + static_cast<size_t>(x0) * 4),
                        static_cast<size_t>(stride));
            cv::Mat gray;
            cv::cvtColor(src, gray, cv::COLOR_BGRA2GRAY);
            cv::Mat templ(th, tw, CV_8UC1, const_cast<uint8_t*>(templGray));
            cv::Mat result;
            cv::matchTemplate(gray, templ, result, cv::TM_CCOEFF_NORMED);
            double best = 0;
            cv::Point loc;
            cv::minMaxLoc(result, nullptr, &best, nullptr, &loc);
            if (best < minScore) { return AGA_VISION_NOT_FOUND; }
            *outCx = x0 + loc.x + tw / 2.0;
            *outCy = y0 + loc.y + th / 2.0;
            *outScore = best;
            return AGA_VISION_SUCCESS;
        }
        catch (...) { return AGA_VISION_ERROR; }
    }
}
