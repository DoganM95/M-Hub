// MCHubFilter: a user-mode (UMDF 2) filter above Microsoft's HID-over-GATT driver, for the Mad Catz M.O.U.S.9 only.
// Extra buttons: Windows' mouse driver passes on buttons 1-5 and drops the rest. The mouse sends all 12 in report F1, so
// whenever F1's button bits change, the filter hands a copy to the mouse's vendor collection as report F2: F2 'M' <F1 data>.
// DPI: the sensor is fixed, so the filter scales X and Y in F1 before Windows sees them, for this mouse only. MC Hub sets
// the scale with an output report that carries "MCH"; the filter keeps it and never passes it to the mouse. It forgets it
// when the mouse reconnects, and MC Hub sends it again. Everything else passes through untouched.
#define WIN32_NO_STATUS // wdf.h brings ntstatus.h
#include <windows.h>
#undef WIN32_NO_STATUS
#include <wdf.h>

#define IOCTL_HID_READ_REPORT            0x000B000B
#define IOCTL_HID_WRITE_REPORT           0x000B000F
#define IOCTL_UMDF_HID_SET_OUTPUT_REPORT 0x000B005B
#define REPORT 10 // F2 is the longest input report: id + 9 bytes
#define RING 8    // reports waiting for hidclass's next read; it re-reads at once, so this only absorbs bursts

typedef struct {
    WDFSPINLOCK lock;
    USHORT buttons;
    UCHAR ring[RING][REPORT];
    ULONG head, count;
    ULONG scale;            // movement x scale / 1000; 0 leaves it untouched
    UCHAR xbit, ybit, bits; // where X and Y sit in F1's data, as MC Hub reads it from Windows' description of the report
    LONG64 restX, restY;    // what scaling left over, carried into the next report so slow movement isn't lost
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

// Hands a report to hidclass's next read. Call with the lock held.
static VOID Queue(CTX *c, const UCHAR *r)
{
    if (c->count == RING) { c->head = (c->head + 1) % RING; c->count--; } // full: drop the oldest
    memcpy(c->ring[(c->head + c->count++) % RING], r, REPORT);
}

// Scales the signed field at bit in the 8 data bytes d.
static VOID Scale(CTX *c, UCHAR *d, UCHAR bit, LONG64 *rest)
{
    ULONG64 v, mask = ((1ull << c->bits) - 1) << bit;
    LONG64 x, lo = -(1ll << (c->bits - 1)), hi = (1ll << (c->bits - 1)) - 1;
    memcpy(&v, d, 8);
    x = (LONG64)((v & mask) >> bit); if (x > hi) x -= 1ll << c->bits;
    *rest += x * c->scale; x = *rest / 1000; *rest -= x * 1000;
    if (x < lo) x = lo;
    if (x > hi) x = hi;
    v = (v & ~mask) | (((ULONG64)x << bit) & mask); memcpy(d, &v, 8);
}

// s: scale (2 bytes), X bit, Y bit, bit size. Anything out of range switches scaling off.
static VOID Settings(CTX *c, const UCHAR *s)
{
    ULONG scale = s[0] | s[1] << 8;
    BOOLEAN ok = s[4] >= 2 && s[4] <= 32 && s[2] + s[4] <= 64 && s[3] + s[4] <= 64 && scale <= 20000;
    WdfSpinLockAcquire(c->lock);
    c->scale = ok && scale != 1000 ? scale : 0; c->xbit = s[2]; c->ybit = s[3]; c->bits = s[4]; c->restX = c->restY = 0;
    WdfSpinLockRelease(c->lock);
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
            UCHAR r[REPORT] = { 0xF2, 'M' };
            c->buttons = buttons; memcpy(r + 2, b + 1, 8); Queue(c, r);
        }
        if (c->scale) { Scale(c, b + 1, c->xbit, &c->restX); Scale(c, b + 1, c->ybit, &c->restY); }
        WdfSpinLockRelease(c->lock);
    }
    WdfRequestCompleteWithInformation(req, st, n);
}

VOID Ioctl(WDFQUEUE q, WDFREQUEST req, size_t outLen, size_t inLen, ULONG code)
{
    WDFDEVICE dev = WdfIoQueueGetDevice(q);
    CTX *c = Ctx(dev);
    UCHAR r[REPORT], *in; size_t n, i; BOOLEAN have = FALSE;
    UNREFERENCED_PARAMETER(outLen); UNREFERENCED_PARAMETER(inLen);
    if (code == IOCTL_UMDF_HID_SET_OUTPUT_REPORT || code == IOCTL_HID_WRITE_REPORT)
    {
        if (NT_SUCCESS(WdfRequestRetrieveInputBuffer(req, 1, (PVOID *)&in, &n)))
            for (i = 0; i + 8 <= n; i++) // wherever the report id ends up, "MCH" marks MC Hub's settings
                if (in[i] == 'M' && in[i + 1] == 'C' && in[i + 2] == 'H') { Settings(c, in + i + 3); WdfRequestCompleteWithInformation(req, STATUS_SUCCESS, n); return; }
        Forward(req, dev); return;
    }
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
