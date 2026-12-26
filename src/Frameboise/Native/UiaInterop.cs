using System;
using System.Runtime.InteropServices;

namespace Frameboise.Native
{
    /// <summary>
    /// The few UI Automation COM methods the detection uses, declared by hand (no package). The <c>_n</c> members
    /// are placeholders that keep the vtable order of UIAutomationClient.h; never call them.
    /// </summary>
    internal static class Uia
    {
        public const int BoundingRectangleProperty = 30001;
        public const int IsOffscreenProperty = 30022;
        public const int TreeScopeElement = 1;
        public const int TreeScopeChildren = 2;

        /// <summary>Cached properties only, no live reference: cheaper for both processes.</summary>
        public const int ElementModeFull = 1;

        public static IUIAutomation Create() => (IUIAutomation)new CUIAutomation();

        [ComImport]
        [Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
        private class CUIAutomation
        {
        }

        [ComImport]
        [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IUIAutomation
        {
            void _1CompareElements();

            void _2CompareRuntimeIds();

            void _3GetRootElement();

            void _4ElementFromHandle();

            void _5ElementFromPoint();

            void _6GetFocusedElement();

            void _7GetRootElementBuildCache();

            [PreserveSig]
            int ElementFromHandleBuildCache(IntPtr hwnd, IUIAutomationCacheRequest cache, out IUIAutomationElement element);

            void _9ElementFromPointBuildCache();

            void _10GetFocusedElementBuildCache();

            void _11CreateTreeWalker();

            void _12ControlViewWalker();

            void _13ContentViewWalker();

            void _14RawViewWalker();

            void _15RawViewCondition();

            IUIAutomationCondition GetControlViewCondition();

            void _17ContentViewCondition();

            IUIAutomationCacheRequest CreateCacheRequest();
        }

        [ComImport]
        [Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IUIAutomationCondition
        {
        }

        [ComImport]
        [Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IUIAutomationCacheRequest
        {
            void AddProperty(int propertyId);

            void AddPattern(int patternId);
        }

        [ComImport]
        [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IUIAutomationElement
        {
            void _1SetFocus();

            void _2GetRuntimeId();

            void _3FindFirst();

            void _4FindAll();

            void _5FindFirstBuildCache();

            [PreserveSig]
            int FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cache, out IUIAutomationElementArray found);

            void _7BuildUpdatedCache();

            void _8GetCurrentPropertyValue();

            void _9GetCurrentPropertyValueEx();

            [PreserveSig]
            int GetCachedPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object value);
        }

        [ComImport]
        [Guid("14314595-b4bc-4055-95f2-58f2e42c9855")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IUIAutomationElementArray
        {
            int GetLength();

            IUIAutomationElement GetElement(int index);
        }
    }
}
