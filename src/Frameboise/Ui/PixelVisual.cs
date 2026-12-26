using System.Windows.Media;

namespace Frameboise.Ui
{
    /// <summary>
    /// A visual whose pictures are scaled as asked. <see cref="RenderOptions"/> only reaches elements: on a plain
    /// <see cref="DrawingVisual"/> it is ignored without a word, and every pixel goes through the slow filter even at 100%.
    /// </summary>
    internal sealed class PixelVisual : DrawingVisual
    {
        public BitmapScalingMode Scaling
        {
            get => VisualBitmapScalingMode;
            set
            {
                if (VisualBitmapScalingMode != value)
                {
                    VisualBitmapScalingMode = value;
                }
            }
        }
    }
}
