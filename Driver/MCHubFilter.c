// MCHubFilter: a user-mode (UMDF 2) filter above Microsoft's HID-over-GATT driver, for the Mad Catz M.O.U.S.9 only.
// Windows' mouse driver passes on buttons 1-5 and drops the rest. The mouse sends all 12 in report F1, so whenever
// F1's button bits change, the filter hands a copy to the mouse's vendor collection as report F2: F2 'M' <F1 data>.
// MC Hub reads that collection. Everything else passes through untouched.
#define WIN32_NO_STATUS // wdf.h brings ntstatus.h
#include <windows.h>
#undef WIN32_NO_STATUS
#include <wdf.h>

#define IOCTL_HID_READ_REPORT 0x000B000B
#define REPORT 10 // F2 is the longest input report: id + 9 bytes
#define RING 8    // copies waiting for hidclass's next read; it re-reads at once, so this only absorbs bursts

typedef struct {
    WDFSPINLOCK lock;
    USHORT buttons;
    UCHAR ring[RING][REPORT];
    ULONG head, count;
} CTX;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(CTX, Ctx)

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD Add;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL Ioctl;
EVT_WDF_REQUEST_COMPLETION_ROUTINE ReadDone;

static VOID Forward(WDFREQUEST req, WDFDEVICE dev)
{
    WDF_REQUEST_SEND_OPTIONS o;
    WDF_REQUEST_SEND_OPTIONS_INIT(&o, WDF_REQUEST_SEND_OPTION_SEND_AND_FORGET);
    if (!WdfRequestSend(req, WdfDeviceGetIoTarget(dev), &o)) WdfRequestComplete(req, WdfRequestGetStatus(req));
}

VOID ReadDone(WDFREQUEST req, WDFIOTARGET target, PWDF_REQUEST_COMPLETION_PARAMS p, WDFCONTEXT context)
{
    CTX *c = (CTX *)context;
    NTSTATUS st = p->IoStatus.Status;
    ULONG_PTR n = p->IoStatus.Information;
    UCHAR *b; size_t len;
    UNREFERENCED_PARAMETER(target);
    if (NT_SUCCESS(st) && n >= 9 && NT_SUCCESS(WdfRequestRetrieveOutputBuffer(req, 9, (PVOID *)&b, &len)) && b[0] == 0xF1)
    {
        USHORT buttons = (USHORT)((b[1] | b[2] << 8) & 0x0FFF); // 12 button bits come first in F1
        WdfSpinLockAcquire(c->lock);
        if (buttons != c->buttons)
        {
            UCHAR *r;
            c->buttons = buttons;
            if (c->count == RING) { c->head = (c->head + 1) % RING; c->count--; } // full: drop the oldest
            r = c->ring[(c->head + c->count++) % RING];
            r[0] = 0xF2; r[1] = 'M'; memcpy(r + 2, b + 1, 8);
        }
        WdfSpinLockRelease(c->lock);
    }
    WdfRequestCompleteWithInformation(req, st, n);
}

VOID Ioctl(WDFQUEUE q, WDFREQUEST req, size_t outLen, size_t inLen, ULONG code)
{
    WDFDEVICE dev = WdfIoQueueGetDevice(q);
    CTX *c = Ctx(dev);
    UCHAR r[REPORT]; BOOLEAN have = FALSE;
    UNREFERENCED_PARAMETER(outLen); UNREFERENCED_PARAMETER(inLen);
    if (code != IOCTL_HID_READ_REPORT) { Forward(req, dev); return; }
    WdfSpinLockAcquire(c->lock);
    if (c->count) { memcpy(r, c->ring[c->head], REPORT); c->head = (c->head + 1) % RING; c->count--; have = TRUE; }
    WdfSpinLockRelease(c->lock);
    if (have)
    {
        PVOID buf; size_t len;
        NTSTATUS st = WdfRequestRetrieveOutputBuffer(req, REPORT, &buf, &len);
        if (NT_SUCCESS(st)) memcpy(buf, r, REPORT);
        WdfRequestCompleteWithInformation(req, st, NT_SUCCESS(st) ? REPORT : 0);
        return;
    }
    WdfRequestFormatRequestUsingCurrentType(req);
    WdfRequestSetCompletionRoutine(req, ReadDone, c);
    if (!WdfRequestSend(req, WdfDeviceGetIoTarget(dev), WDF_NO_SEND_OPTIONS)) WdfRequestComplete(req, WdfRequestGetStatus(req));
}

NTSTATUS Add(WDFDRIVER driver, PWDFDEVICE_INIT init)
{
    WDF_OBJECT_ATTRIBUTES a; WDF_IO_QUEUE_CONFIG qc; WDFDEVICE dev; NTSTATUS st;
    UNREFERENCED_PARAMETER(driver);
    WdfFdoInitSetFilter(init);
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&a, CTX);
    st = WdfDeviceCreate(&init, &a, &dev);
    if (!NT_SUCCESS(st)) return st;
    WDF_OBJECT_ATTRIBUTES_INIT(&a); a.ParentObject = dev;
    st = WdfSpinLockCreate(&a, &Ctx(dev)->lock);
    if (!NT_SUCCESS(st)) return st;
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&qc, WdfIoQueueDispatchParallel);
    qc.EvtIoDeviceControl = Ioctl; // every other request type goes straight down, as this is a filter
    return WdfIoQueueCreate(dev, &qc, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
}

NTSTATUS DriverEntry(PDRIVER_OBJECT d, PUNICODE_STRING path)
{
    WDF_DRIVER_CONFIG cfg;
    WDF_DRIVER_CONFIG_INIT(&cfg, Add);
    return WdfDriverCreate(d, path, WDF_NO_OBJECT_ATTRIBUTES, &cfg, WDF_NO_HANDLE);
}
