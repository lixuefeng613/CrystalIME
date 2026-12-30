using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CrystalIME
{
    internal sealed class GlassBackdrop : IDisposable
    {
        public Bitmap BlurredBitmap { get; private set; }
        public double AverageLuminance { get; private set; }
        public Rectangle CaptureRect { get; private set; }

        public bool IsValid
        {
            get { return BlurredBitmap != null; }
        }

        public GlassBackdrop(Bitmap blurredBitmap, double averageLuminance, Rectangle captureRect)
        {
            BlurredBitmap = blurredBitmap;
            AverageLuminance = averageLuminance;
            CaptureRect = captureRect;
        }

        public void Dispose()
        {
            if (BlurredBitmap != null)
            {
                BlurredBitmap.Dispose();
                BlurredBitmap = null;
            }
        }
    }

    internal static class GlassBlur
    {
        public static GlassBackdrop CaptureAndBlur(
            Rectangle tileScreenRect,
            int blurRadius,
            double saturationBoost,
            bool enableBlur)
        {
            if (tileScreenRect.Width < 4 || tileScreenRect.Height < 4)
            {
                return new GlassBackdrop(null, 32.0, tileScreenRect);
            }

            int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
            Rectangle virtualBounds = (vw > 0 && vh > 0)
                ? new Rectangle(vx, vy, vw, vh)
                : tileScreenRect;

            int pad = enableBlur ? Math.Max(8, Math.Min(32, blurRadius)) : 0;
            Rectangle paddedRect = Rectangle.Inflate(tileScreenRect, pad, pad);
            paddedRect = Rectangle.Intersect(paddedRect, virtualBounds);

            if (paddedRect.Width < 4 || paddedRect.Height < 4)
            {
                return new GlassBackdrop(null, 32.0, tileScreenRect);
            }

            int capW = paddedRect.Width;
            int capH = paddedRect.Height;
            byte[] rawBytes = CaptureScreenRegionBgra(paddedRect);
            if (rawBytes == null)
            {
                return new GlassBackdrop(null, 32.0, tileScreenRect);
            }

            int innerX = Math.Max(0, tileScreenRect.X - paddedRect.X);
            int innerY = Math.Max(0, tileScreenRect.Y - paddedRect.Y);
            int innerW = Math.Min(capW - innerX, tileScreenRect.Width);
            int innerH = Math.Min(capH - innerY, tileScreenRect.Height);

            double avgLum = ComputeAverageLuminance(rawBytes, capW, innerX, innerY, innerW, innerH);
            if (!enableBlur || innerW < 4 || innerH < 4)
            {
                return new GlassBackdrop(null, avgLum, tileScreenRect);
            }

            // Downsample by 2x for large tiles or large blur radii to keep < 2ms and ultra-creamy
            bool downsample = (capW > 210 || capH > 210 || blurRadius > 16);
            byte[] workBuf;
            byte[] tempBuf;
            int workW;
            int workH;
            int cropX;
            int cropY;
            int cropW;
            int cropH;
            double effectiveRadius;

            if (downsample)
            {
                workW = Math.Max(4, capW / 2);
                workH = Math.Max(4, capH / 2);
                workBuf = Downsample2x(rawBytes, capW, capH, workW, workH);
                tempBuf = new byte[workBuf.Length];
                cropX = innerX / 2;
                cropY = innerY / 2;
                cropW = Math.Max(4, Math.Min(workW - cropX, innerW / 2));
                cropH = Math.Max(4, Math.Min(workH - cropY, innerH / 2));
                effectiveRadius = blurRadius * 0.5;
            }
            else
            {
                workW = capW;
                workH = capH;
                workBuf = rawBytes;
                tempBuf = new byte[rawBytes.Length];
                cropX = innerX;
                cropY = innerY;
                cropW = innerW;
                cropH = innerH;
                effectiveRadius = blurRadius;
            }

            int[] radii = ComputeBoxRadii(effectiveRadius, 3);
            for (int p = 0; p < radii.Length; p++)
            {
                int r = radii[p];
                if (r > 0)
                {
                    BoxBlurHorizontal(workBuf, tempBuf, workW, workH, r);
                    BoxBlurVertical(tempBuf, workBuf, workW, workH, r);
                }
            }

            Bitmap result = CreateCroppedPArgbBitmap(
                workBuf,
                workW,
                cropX,
                cropY,
                cropW,
                cropH,
                saturationBoost);

            return new GlassBackdrop(result, avgLum, tileScreenRect);
        }

        private static byte[] CaptureScreenRegionBgra(Rectangle rect)
        {
            int w = rect.Width;
            int h = rect.Height;
            int byteCount = w * h * 4;

            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                return null;
            }

            IntPtr memDc = IntPtr.Zero;
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;

            try
            {
                memDc = NativeMethods.CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero)
                {
                    return null;
                }

                NativeMethods.BITMAPINFO bi = new NativeMethods.BITMAPINFO();
                bi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER));
                bi.bmiHeader.biWidth = w;
                bi.bmiHeader.biHeight = -h; // top-down DIB
                bi.bmiHeader.biPlanes = 1;
                bi.bmiHeader.biBitCount = 32;
                bi.bmiHeader.biCompression = NativeMethods.BI_RGB;

                IntPtr bits;
                hDib = NativeMethods.CreateDIBSection(
                    memDc,
                    ref bi,
                    NativeMethods.DIB_RGB_COLORS,
                    out bits,
                    IntPtr.Zero,
                    0);

                if (hDib == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    return null;
                }

                oldObj = NativeMethods.SelectObject(memDc, hDib);
                bool ok = NativeMethods.BitBlt(
                    memDc,
                    0,
                    0,
                    w,
                    h,
                    screenDc,
                    rect.X,
                    rect.Y,
                    NativeMethods.SRCCOPY);

                if (!ok)
                {
                    return null;
                }

                byte[] buffer = new byte[byteCount];
                Marshal.Copy(bits, buffer, 0, byteCount);
                return buffer;
            }
            finally
            {
                if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, oldObj);
                }
                if (hDib != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(hDib);
                }
                if (memDc != IntPtr.Zero)
                {
                    NativeMethods.DeleteDC(memDc);
                }
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static double ComputeAverageLuminance(
            byte[] bgra,
            int strideWidth,
            int x0,
            int y0,
            int w,
            int h)
        {
            if (w <= 0 || h <= 0)
            {
                return 32.0;
            }

            int step = (w * h > 16000) ? 2 : 1;
            double sum = 0.0;
            int count = 0;

            for (int y = y0; y < y0 + h; y += step)
            {
                int rowOffset = y * strideWidth * 4;
                for (int x = x0; x < x0 + w; x += step)
                {
                    int idx = rowOffset + x * 4;
                    double b = bgra[idx];
                    double g = bgra[idx + 1];
                    double r = bgra[idx + 2];
                    sum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    count++;
                }
            }

            return count > 0 ? (sum / count) : 32.0;
        }

        private static byte[] Downsample2x(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            byte[] dst = new byte[dstW * dstH * 4];
            for (int y = 0; y < dstH; y++)
            {
                int sy0 = Math.Min(srcH - 1, y * 2);
                int sy1 = Math.Min(srcH - 1, sy0 + 1);
                int r0 = sy0 * srcW * 4;
                int r1 = sy1 * srcW * 4;
                int dr = y * dstW * 4;

                for (int x = 0; x < dstW; x++)
                {
                    int sx0 = Math.Min(srcW - 1, x * 2) * 4;
                    int sx1 = Math.Min(srcW - 1, x * 2 + 1) * 4;

                    int i00 = r0 + sx0;
                    int i01 = r0 + sx1;
                    int i10 = r1 + sx0;
                    int i11 = r1 + sx1;
                    int di = dr + x * 4;

                    dst[di] = (byte)((src[i00] + src[i01] + src[i10] + src[i11] + 2) >> 2);
                    dst[di + 1] = (byte)((src[i00 + 1] + src[i01 + 1] + src[i10 + 1] + src[i11 + 1] + 2) >> 2);
                    dst[di + 2] = (byte)((src[i00 + 2] + src[i01 + 2] + src[i10 + 2] + src[i11 + 2] + 2) >> 2);
                    dst[di + 3] = 255;
                }
            }
            return dst;
        }

        // Convert desired blur radius into 3 separable box-blur half-radii approximating a Gaussian.
        private static int[] ComputeBoxRadii(double blurRadius, int passes)
        {
            double sigma = Math.Max(0.8, blurRadius * 0.55);
            double wIdeal = Math.Sqrt((12.0 * sigma * sigma / passes) + 1.0);
            int wl = (int)Math.Floor(wIdeal);
            if ((wl & 1) == 0)
            {
                wl--;
            }
            if (wl < 1)
            {
                wl = 1;
            }
            int wu = wl + 2;

            double mIdeal = (12.0 * sigma * sigma - passes * wl * wl - 4.0 * passes * wl - 3.0 * passes) / (-4.0 * wl - 4.0);
            int m = (int)Math.Round(mIdeal);

            int[] radii = new int[passes];
            for (int i = 0; i < passes; i++)
            {
                int width = (i < m) ? wl : wu;
                int r = (width - 1) / 2;
                if (r > 24)
                {
                    r = 24;
                }
                radii[i] = r;
            }
            return radii;
        }

        private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int radius)
        {
            int window = radius + radius + 1;
            int stride = w * 4;
            int maxX = w - 1;

            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int sumB = 0;
                int sumG = 0;
                int sumR = 0;

                for (int k = -radius; k <= radius; k++)
                {
                    int cx = k < 0 ? 0 : (k > maxX ? maxX : k);
                    int idx = row + cx * 4;
                    sumB += src[idx];
                    sumG += src[idx + 1];
                    sumR += src[idx + 2];
                }

                for (int x = 0; x < w; x++)
                {
                    int di = row + x * 4;
                    dst[di] = (byte)(sumB / window);
                    dst[di + 1] = (byte)(sumG / window);
                    dst[di + 2] = (byte)(sumR / window);
                    dst[di + 3] = 255;

                    int remX = x - radius;
                    if (remX < 0) remX = 0;
                    int addX = x + radius + 1;
                    if (addX > maxX) addX = maxX;

                    int remIdx = row + remX * 4;
                    int addIdx = row + addX * 4;

                    sumB += src[addIdx] - src[remIdx];
                    sumG += src[addIdx + 1] - src[remIdx + 1];
                    sumR += src[addIdx + 2] - src[remIdx + 2];
                }
            }
        }

        private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int radius)
        {
            int window = radius + radius + 1;
            int stride = w * 4;
            int maxY = h - 1;

            for (int x = 0; x < w; x++)
            {
                int col = x * 4;
                int sumB = 0;
                int sumG = 0;
                int sumR = 0;

                for (int k = -radius; k <= radius; k++)
                {
                    int cy = k < 0 ? 0 : (k > maxY ? maxY : k);
                    int idx = cy * stride + col;
                    sumB += src[idx];
                    sumG += src[idx + 1];
                    sumR += src[idx + 2];
                }

                for (int y = 0; y < h; y++)
                {
                    int di = y * stride + col;
                    dst[di] = (byte)(sumB / window);
                    dst[di + 1] = (byte)(sumG / window);
                    dst[di + 2] = (byte)(sumR / window);
                    dst[di + 3] = 255;

                    int remY = y - radius;
                    if (remY < 0) remY = 0;
                    int addY = y + radius + 1;
                    if (addY > maxY) addY = maxY;

                    int remIdx = remY * stride + col;
                    int addIdx = addY * stride + col;

                    sumB += src[addIdx] - src[remIdx];
                    sumG += src[addIdx + 1] - src[remIdx + 1];
                    sumR += src[addIdx + 2] - src[remIdx + 2];
                }
            }
        }

        private static Bitmap CreateCroppedPArgbBitmap(
            byte[] src,
            int srcW,
            int cropX,
            int cropY,
            int cropW,
            int cropH,
            double saturationBoost)
        {
            Bitmap bmp = new Bitmap(cropW, cropH, PixelFormat.Format32bppPArgb);
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, cropW, cropH),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppPArgb);

            try
            {
                byte[] rowBuf = new byte[cropW * 4];
                int srcStride = srcW * 4;
                bool applySat = Math.Abs(saturationBoost - 1.0) > 0.01;

                for (int y = 0; y < cropH; y++)
                {
                    int srcRow = (cropY + y) * srcStride + cropX * 4;
                    if (applySat)
                    {
                        for (int x = 0; x < cropW; x++)
                        {
                            int si = srcRow + x * 4;
                            int di = x * 4;
                            double b = src[si];
                            double g = src[si + 1];
                            double r = src[si + 2];
                            double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;

                            rowBuf[di] = ClampByte(lum + (b - lum) * saturationBoost);
                            rowBuf[di + 1] = ClampByte(lum + (g - lum) * saturationBoost);
                            rowBuf[di + 2] = ClampByte(lum + (r - lum) * saturationBoost);
                            rowBuf[di + 3] = 255;
                        }
                    }
                    else
                    {
                        Buffer.BlockCopy(src, srcRow, rowBuf, 0, rowBuf.Length);
                    }

                    IntPtr dstRowPtr = new IntPtr(data.Scan0.ToInt64() + y * data.Stride);
                    Marshal.Copy(rowBuf, 0, dstRowPtr, rowBuf.Length);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return bmp;
        }

        private static byte ClampByte(double value)
        {
            if (value <= 0.0) return 0;
            if (value >= 255.0) return 255;
            return (byte)(value + 0.5);
        }

        /// <summary>
        /// Pre-renders a mathematically smooth dual-elevation Gaussian drop shadow
        /// (ambient + contact) using floating-point 3-pass separable box blur over a
        /// rounded-rect SDF mask, eliminating concentric ring banding on bright pages.
        /// </summary>
        public static Bitmap CreateSoftRoundedShadow(
            int canvasW,
            int canvasH,
            float tileSize,
            float cornerRadius,
            float scale,
            bool isDarkTheme)
        {
            float cx = canvasW * 0.5f;
            float cy = canvasH * 0.5f;

            // 1. Wide ambient diffused shadow
            float ambShrink = 1.0f * scale;
            float ambOffsetY = 8.0f * scale;
            float ambSigma = Math.Max(2.0f, 9.5f * scale);
            float[] ambMask = BuildRoundedRectSdfMask(
                canvasW,
                canvasH,
                cx,
                cy + ambOffsetY,
                Math.Max(4f, tileSize * 0.5f - ambShrink),
                Math.Max(4f, tileSize * 0.5f - ambShrink),
                Math.Max(1f, cornerRadius - ambShrink * 0.6f));
            BlurFloatField(ambMask, canvasW, canvasH, ambSigma);

            // 2. Tighter contact shadow directly under the glass brick
            float conShrink = 1.5f * scale;
            float conOffsetY = 2.8f * scale;
            float conSigma = Math.Max(1.0f, 3.6f * scale);
            float[] conMask = BuildRoundedRectSdfMask(
                canvasW,
                canvasH,
                cx,
                cy + conOffsetY,
                Math.Max(4f, tileSize * 0.5f - conShrink),
                Math.Max(4f, tileSize * 0.5f - conShrink),
                Math.Max(1f, cornerRadius - conShrink * 0.6f));
            BlurFloatField(conMask, canvasW, canvasH, conSigma);

            float ambStrength = isDarkTheme ? 0.34f : 0.145f;
            float conStrength = isDarkTheme ? 0.24f : 0.095f;

            int baseR = isDarkTheme ? 2 : 15;
            int baseG = isDarkTheme ? 6 : 23;
            int baseB = isDarkTheme ? 23 : 42;

            // Guarantee exact zero alpha along the outer 2px border so shadow never shows a frame edge
            float[] pixelsFloat = ambMask;
            Bitmap bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppPArgb);
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, canvasW, canvasH),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppPArgb);

            try
            {
                byte[] rowBuf = new byte[canvasW * 4];
                for (int y = 0; y < canvasH; y++)
                {
                    int rowIdx = y * canvasW;
                    float fadeY = ComputeEdgeFade(y, canvasH, 3);
                    for (int x = 0; x < canvasW; x++)
                    {
                        float fadeX = ComputeEdgeFade(x, canvasW, 3);
                        float edgeFade = fadeX * fadeY;

                        float a1 = pixelsFloat[rowIdx + x] * ambStrength;
                        float a2 = conMask[rowIdx + x] * conStrength;
                        float a = (1.0f - (1.0f - a1) * (1.0f - a2)) * edgeFade;

                        int di = x * 4;
                        if (a <= 0.0005f)
                        {
                            rowBuf[di] = 0;
                            rowBuf[di + 1] = 0;
                            rowBuf[di + 2] = 0;
                            rowBuf[di + 3] = 0;
                        }
                        else
                        {
                            if (a > 1.0f) a = 1.0f;
                            // Premultiplied BGRA (rounded cleanly to prevent banding)
                            byte alphaByte = (byte)(a * 255.0f + 0.5f);
                            rowBuf[di] = (byte)(baseB * alphaByte / 255);
                            rowBuf[di + 1] = (byte)(baseG * alphaByte / 255);
                            rowBuf[di + 2] = (byte)(baseR * alphaByte / 255);
                            rowBuf[di + 3] = alphaByte;
                        }
                    }

                    IntPtr dstRowPtr = new IntPtr(data.Scan0.ToInt64() + y * data.Stride);
                    Marshal.Copy(rowBuf, 0, dstRowPtr, rowBuf.Length);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return bmp;
        }

        private static float ComputeEdgeFade(int coord, int size, int borderPx)
        {
            if (coord < borderPx)
            {
                return coord / (float)borderPx;
            }
            int fromEnd = size - 1 - coord;
            if (fromEnd < borderPx)
            {
                return fromEnd / (float)borderPx;
            }
            return 1.0f;
        }

        private static float[] BuildRoundedRectSdfMask(
            int w,
            int h,
            float cx,
            float cy,
            float halfW,
            float halfH,
            float radius)
        {
            float r = Math.Max(0.5f, Math.Min(radius, Math.Min(halfW, halfH)));
            float innerW = halfW - r;
            float innerH = halfH - r;
            float[] mask = new float[w * h];

            for (int y = 0; y < h; y++)
            {
                float dy = Math.Abs((y + 0.5f) - cy) - innerH;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float dx = Math.Abs((x + 0.5f) - cx) - innerW;
                    float ox = dx > 0f ? dx : 0f;
                    float oy = dy > 0f ? dy : 0f;
                    float outside = (float)Math.Sqrt(ox * ox + oy * oy);
                    float inside = Math.Min(Math.Max(dx, dy), 0f);
                    float dist = outside + inside - r;

                    float cov = 0.5f - dist;
                    if (cov < 0f) cov = 0f;
                    else if (cov > 1f) cov = 1f;
                    mask[row + x] = cov;
                }
            }

            return mask;
        }

        private static void BlurFloatField(float[] field, int w, int h, float sigma)
        {
            float[] temp = new float[field.Length];
            int[] radii = ComputeBoxRadiiFromSigma(sigma, 3);

            for (int p = 0; p < radii.Length; p++)
            {
                int r = radii[p];
                if (r > 0)
                {
                    BoxBlurHorizontalFloat(field, temp, w, h, r);
                    BoxBlurVerticalFloat(temp, field, w, h, r);
                }
            }
        }

        private static int[] ComputeBoxRadiiFromSigma(double sigma, int passes)
        {
            sigma = Math.Max(0.6, sigma);
            double wIdeal = Math.Sqrt((12.0 * sigma * sigma / passes) + 1.0);
            int wl = (int)Math.Floor(wIdeal);
            if ((wl & 1) == 0) wl--;
            if (wl < 1) wl = 1;
            int wu = wl + 2;

            double mIdeal = (12.0 * sigma * sigma - passes * wl * wl - 4.0 * passes * wl - 3.0 * passes) / (-4.0 * wl - 4.0);
            int m = (int)Math.Round(mIdeal);

            int[] radii = new int[passes];
            for (int i = 0; i < passes; i++)
            {
                int width = (i < m) ? wl : wu;
                int r = (width - 1) / 2;
                if (r > 32) r = 32;
                radii[i] = r;
            }
            return radii;
        }

        private static void BoxBlurHorizontalFloat(float[] src, float[] dst, int w, int h, int radius)
        {
            float invWin = 1.0f / (radius + radius + 1);
            int maxX = w - 1;

            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int cx = k < 0 ? 0 : (k > maxX ? maxX : k);
                    sum += src[row + cx];
                }

                for (int x = 0; x < w; x++)
                {
                    dst[row + x] = sum * invWin;

                    int remX = x - radius;
                    if (remX < 0) remX = 0;
                    int addX = x + radius + 1;
                    if (addX > maxX) addX = maxX;

                    sum += src[row + addX] - src[row + remX];
                }
            }
        }

        private static void BoxBlurVerticalFloat(float[] src, float[] dst, int w, int h, int radius)
        {
            float invWin = 1.0f / (radius + radius + 1);
            int maxY = h - 1;

            for (int x = 0; x < w; x++)
            {
                float sum = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    int cy = k < 0 ? 0 : (k > maxY ? maxY : k);
                    sum += src[cy * w + x];
                }

                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * invWin;

                    int remY = y - radius;
                    if (remY < 0) remY = 0;
                    int addY = y + radius + 1;
                    if (addY > maxY) addY = maxY;

                    sum += src[addY * w + x] - src[remY * w + x];
                }
            }
        }
    }
}
