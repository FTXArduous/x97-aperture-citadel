using System.Drawing;
using System.Runtime.InteropServices;

namespace Woee;

// Minimal UI Automation COM surface. Placeholder slots keep the vtable order identical to UIAutomationClient.h;
// only the members marked with their real names are ever called.

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void Slot0();
    void Slot1();
    void Slot2();
    void ElementFromHandle(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement element);
    void Slot4();
    void Slot5();
    void Slot6();
    void Slot7();
    void Slot8();
    void Slot9();
    void Slot10();
    void Slot11();
    void Slot12();
    void Slot13();
    void Slot14();
    void Slot15();
    void Slot16();
    void Slot17();
    void CreateTrueCondition(out IntPtr condition);
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void Slot0();
    void Slot1();
    void Slot2();
    void FindAll(int scope, IntPtr condition, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationElementArray elements);
    void Slot4();
    void Slot5();
    void Slot6();
    void Slot7();
    void Slot8();
    void Slot9();
    void Slot10();
    void Slot11();
    void Slot12();
    void GetCurrentPattern(int patternId, out IntPtr pattern);
    void Slot14();
    void Slot15();
    void Slot16();
    void Slot17();
    void Slot18();
    void Slot19();
    void get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string name);
    void Slot21();
    void Slot22();
    void Slot23();
    void Slot24();
    void Slot25();
    void get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string automationId);
    void get_CurrentClassName([MarshalAs(UnmanagedType.BStr)] out string className);
    void Slot28();
    void Slot29();
    void Slot30();
    void Slot31();
    void Slot32();
    void get_CurrentNativeWindowHandle(out IntPtr hwnd);
    void Slot34();
    void get_CurrentIsOffscreen([MarshalAs(UnmanagedType.Bool)] out bool offscreen);
    void Slot36();
    void Slot37();
    void Slot38();
    void Slot39();
    void get_CurrentBoundingRectangle(out UiaRect rect);
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    void get_Length(out int length);
    void GetElement(int index, [MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement element);
}

[ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationInvokePattern
{
    void Invoke();
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

internal sealed class TrayItem
{
    public string Name { get; init; } = "";
    public string AutomationId { get; init; } = "";
    public string ClassName { get; init; } = "";
    public Rectangle Bounds { get; init; }
    public bool Offscreen { get; init; }
    public IUIAutomationElement Element { get; init; } = null!;
}

internal sealed class TrayAutomation
{
    private const int TreeScopeDescendants = 0x4;
    private const int UiaInvokePatternId = 10000;
    private static readonly Guid AutomationClsid = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    private readonly IUIAutomation _automation;

    public TrayAutomation()
    {
        var type = Type.GetTypeFromCLSID(AutomationClsid, throwOnError: true)!;
        _automation = (IUIAutomation)Activator.CreateInstance(type)!;
    }

    public List<TrayItem> Scan(IntPtr shellTrayHwnd)
    {
        var items = new List<TrayItem>();
        _automation.ElementFromHandle(shellTrayHwnd, out var root);
        _automation.CreateTrueCondition(out IntPtr condition);
        root.FindAll(TreeScopeDescendants, condition, out var array);
        array.get_Length(out int count);
        for (int i = 0; i < count; i++)
        {
            array.GetElement(i, out var element);
            element.get_CurrentName(out string name);
            element.get_CurrentAutomationId(out string automationId);
            element.get_CurrentClassName(out string className);
            element.get_CurrentIsOffscreen(out bool offscreen);
            element.get_CurrentBoundingRectangle(out UiaRect r);
            items.Add(new TrayItem
            {
                Name = name ?? "",
                AutomationId = automationId ?? "",
                ClassName = className ?? "",
                Bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom),
                Offscreen = offscreen,
                Element = element,
            });
        }

        return items;
    }

    public bool Invoke(TrayItem item)
    {
        item.Element.GetCurrentPattern(UiaInvokePatternId, out IntPtr pattern);
        if (pattern == IntPtr.Zero)
        {
            return false;
        }

        var invoke = (IUIAutomationInvokePattern)Marshal.GetObjectForIUnknown(pattern);
        Marshal.Release(pattern);
        invoke.Invoke();
        return true;
    }
}
