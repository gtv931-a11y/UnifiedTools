using System;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace UnifiedTools.Helpers
{
    /// <summary>
    /// Loads ribbon icons from embedded resources first, then from an "Icons" folder next to the DLL.
    /// The decode size is computed from the image DPI, so a 96x96 px icon saved at 288 dpi is shown at
    /// 32x32 device-independent units (large) or 16x16 (small) instead of being shrunk.
    /// </summary>
    public static class IconLoader
    {
        private const string ResourcePrefix = "UnifiedTools.Resources.Icons.";
        private const int LargeSize = 32;
        private const int SmallSize = 16;

        public static void Apply(ButtonData data, string fileName)
        {
            byte[] bytes = ReadBytes(fileName);
            if (bytes == null)
            {
                return;
            }

            BitmapSource large = Decode(bytes, LargeSize);
            BitmapSource small = Decode(bytes, SmallSize);
            if (large != null)
            {
                data.LargeImage = large;
            }
            if (small != null)
            {
                data.Image = small;
            }
        }

        public static void Apply(RibbonButton button, string fileName)
        {
            byte[] bytes = ReadBytes(fileName);
            if (bytes == null)
            {
                return;
            }

            BitmapSource large = Decode(bytes, LargeSize);
            BitmapSource small = Decode(bytes, SmallSize);
            if (large != null)
            {
                button.LargeImage = large;
            }
            if (small != null)
            {
                button.Image = small;
            }
        }

        private static byte[] ReadBytes(string fileName)
        {
            return ReadEmbedded(fileName) ?? ReadFromDisk(fileName);
        }

        private static byte[] ReadEmbedded(string fileName)
        {
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + fileName))
                {
                    if (stream == null)
                    {
                        return null;
                    }
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static byte[] ReadFromDisk(string fileName)
        {
            try
            {
                string baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string path = Path.Combine(baseDir, "Icons", fileName);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Decodes the image so that its size in device-independent units equals targetSize,
        /// taking the DPI stored in the PNG into account.
        /// </summary>
        private static BitmapSource Decode(byte[] bytes, int targetSize)
        {
            try
            {
                double dpi = 96.0;
                using (var probe = new MemoryStream(bytes))
                {
                    BitmapDecoder decoder = BitmapDecoder.Create(
                        probe, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (decoder.Frames[0].DpiX > 0)
                    {
                        dpi = decoder.Frames[0].DpiX;
                    }
                }

                int pixels = Math.Max(1, (int)Math.Round(targetSize * dpi / 96.0));

                var image = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    image.BeginInit();
                    image.StreamSource = ms;
                    image.DecodePixelWidth = pixels;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                }
                image.Freeze();
                return image;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
