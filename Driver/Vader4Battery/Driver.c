#include <ntddk.h>
#include <wdf.h>
#include <usb.h>
#include <usbioctl.h>
#include <wdmsec.h>
#include "Vader4Battery.h"

#define VADER4_MODEL 85
#define VADER4_POOL_TAG '4daV'

typedef struct _REQUEST_CONTEXT {
    PURB Urb;
} REQUEST_CONTEXT;

typedef struct _FILTER_CONTEXT {
    BOOLEAN Counted;
} FILTER_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(REQUEST_CONTEXT, RequestGetContext)
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(FILTER_CONTEXT, FilterGetContext)

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD EvtDeviceAdd;
EVT_WDF_OBJECT_CONTEXT_CLEANUP EvtFilterCleanup;
EVT_WDF_IO_QUEUE_IO_INTERNAL_DEVICE_CONTROL EvtInternalDeviceControl;
EVT_WDF_IO_QUEUE_IO_DEFAULT EvtIoDefault;
EVT_WDF_REQUEST_COMPLETION_ROUTINE EvtRequestCompletion;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL EvtControlDeviceControl;

static WDFDRIVER g_Driver;
static WDFDEVICE g_ControlDevice;
static WDFSPINLOCK g_Lock;
static VADER4_BATTERY_INFO g_Info;
static LONG g_FilterCount;

#pragma alloc_text(PAGE, DriverEntry)
#pragma alloc_text(PAGE, EvtDeviceAdd)
#pragma alloc_text(PAGE, EvtFilterCleanup)
#pragma alloc_text(PAGE, EvtControlDeviceControl)

static VOID
Observe(
    _In_reads_(32) const UCHAR* Packet
    )
{
    UCHAR raw;
    LONG percentage;

    if (Packet[14] != 0xA5 || Packet[15] != 16 || Packet[16] != VADER4_MODEL) {
        return;
    }

    raw = Packet[23];
    percentage = -1;
    if (raw <= 4) {
        percentage = (LONG)raw * 25;
    } else if (raw <= 100) {
        percentage = (LONG)raw;
    }

    WdfSpinLockAcquire(g_Lock);
    g_Info.Version = VADER4_BATTERY_VERSION;
    g_Info.Percentage = percentage;
    g_Info.Raw = raw;
    g_Info.DeviceId = Packet[16];
    g_Info.ConnectType = Packet[25];
    g_Info.Flags = VADER4_BATTERY_FLAG_SEEN;
    WdfSpinLockRelease(g_Lock);
}

static VOID
InspectUrb(
    _In_ PURB Urb
    )
{
    struct _URB_BULK_OR_INTERRUPT_TRANSFER* transfer;
    ULONG length;
    PUCHAR source;
    UCHAR local[32];

    if (Urb->UrbHeader.Length < sizeof(struct _URB_BULK_OR_INTERRUPT_TRANSFER) ||
        Urb->UrbHeader.Function != URB_FUNCTION_BULK_OR_INTERRUPT_TRANSFER ||
        !USBD_SUCCESS(Urb->UrbHeader.Status)) {
        return;
    }

    transfer = &Urb->UrbBulkOrInterruptTransfer;
    if ((transfer->TransferFlags & USBD_TRANSFER_DIRECTION_IN) == 0 ||
        transfer->TransferBufferMDL == NULL) {
        return;
    }

    length = MmGetMdlByteCount(transfer->TransferBufferMDL);
    if (length > transfer->TransferBufferLength) {
        length = transfer->TransferBufferLength;
    }
    if (length < sizeof(local)) {
        return;
    }

    source = MmGetSystemAddressForMdlSafe(
        transfer->TransferBufferMDL,
        NormalPagePriority | MdlMappingNoExecute);
    if (source == NULL) {
        return;
    }

    RtlCopyMemory(local, source, sizeof(local));
    Observe(local);
}

static NTSTATUS
CreateControlDevice(
    VOID
    )
{
    NTSTATUS status;
    PWDFDEVICE_INIT init;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDFQUEUE queue;
    DECLARE_CONST_UNICODE_STRING(deviceName, L"\\Device\\Vader4Battery");
    DECLARE_CONST_UNICODE_STRING(symbolicName, L"\\DosDevices\\Vader4Battery");
    DECLARE_CONST_UNICODE_STRING(sddl, L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;WD)");

    PAGED_CODE();

    if (g_ControlDevice != NULL) {
        return STATUS_SUCCESS;
    }

    init = WdfControlDeviceInitAllocate(g_Driver, &sddl);
    if (init == NULL) {
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    WdfDeviceInitSetIoType(init, WdfDeviceIoBuffered);
    WdfDeviceInitSetExclusive(init, FALSE);
    status = WdfDeviceInitAssignName(init, &deviceName);
    if (!NT_SUCCESS(status)) {
        WdfDeviceInitFree(init);
        return status;
    }

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    status = WdfDeviceCreate(&init, &attributes, &g_ControlDevice);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = WdfDeviceCreateSymbolicLink(g_ControlDevice, &symbolicName);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(g_ControlDevice);
        g_ControlDevice = NULL;
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = EvtControlDeviceControl;
    status = WdfIoQueueCreate(g_ControlDevice, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, &queue);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(g_ControlDevice);
        g_ControlDevice = NULL;
        return status;
    }

    WdfControlFinishInitializing(g_ControlDevice);
    return STATUS_SUCCESS;
}

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_ PUNICODE_STRING RegistryPath
    )
{
    NTSTATUS status;
    WDF_DRIVER_CONFIG config;
    WDF_OBJECT_ATTRIBUTES attributes;

    PAGED_CODE();

    g_Info.Version = VADER4_BATTERY_VERSION;
    g_Info.Percentage = -1;

    WDF_DRIVER_CONFIG_INIT(&config, EvtDeviceAdd);
    config.DriverPoolTag = VADER4_POOL_TAG;
    status = WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, &g_Driver);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = g_Driver;
    status = WdfSpinLockCreate(&attributes, &g_Lock);
    return status;
}

NTSTATUS
EvtDeviceAdd(
    _In_ WDFDRIVER Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
    )
{
    NTSTATUS status;
    WDFDEVICE device;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_IO_QUEUE_CONFIG queueConfig;

    UNREFERENCED_PARAMETER(Driver);
    PAGED_CODE();

    WdfFdoInitSetFilter(DeviceInit);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, REQUEST_CONTEXT);
    WdfDeviceInitSetRequestAttributes(DeviceInit, &attributes);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, FILTER_CONTEXT);
    attributes.EvtCleanupCallback = EvtFilterCleanup;
    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoInternalDeviceControl = EvtInternalDeviceControl;
    queueConfig.EvtIoDefault = EvtIoDefault;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = CreateControlDevice();
    if (!NT_SUCCESS(status)) {
        return status;
    }

    InterlockedIncrement(&g_FilterCount);
    FilterGetContext(device)->Counted = TRUE;
    return STATUS_SUCCESS;
}

VOID
EvtFilterCleanup(
    _In_ WDFOBJECT Object
    )
{
    PAGED_CODE();

    if (!FilterGetContext((WDFDEVICE)Object)->Counted) {
        return;
    }

    if (InterlockedDecrement(&g_FilterCount) == 0 && g_ControlDevice != NULL) {
        WdfObjectDelete(g_ControlDevice);
        g_ControlDevice = NULL;
    }
}

VOID
EvtIoDefault(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request
    )
{
    WDF_REQUEST_SEND_OPTIONS options;

    WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SEND_AND_FORGET);
    if (!WdfRequestSend(Request, WdfDeviceGetIoTarget(WdfIoQueueGetDevice(Queue)), &options)) {
        WdfRequestComplete(Request, WdfRequestGetStatus(Request));
    }
}

VOID
EvtInternalDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
    )
{
    WDFIOTARGET target;
    PIRP irp;
    PIO_STACK_LOCATION stack;

    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    target = WdfDeviceGetIoTarget(WdfIoQueueGetDevice(Queue));
    if (IoControlCode == IOCTL_INTERNAL_USB_SUBMIT_URB) {
        irp = WdfRequestWdmGetIrp(Request);
        stack = IoGetCurrentIrpStackLocation(irp);
        RequestGetContext(Request)->Urb = (PURB)stack->Parameters.Others.Argument1;
        WdfRequestFormatRequestUsingCurrentType(Request);
        WdfRequestSetCompletionRoutine(Request, EvtRequestCompletion, NULL);
        if (!WdfRequestSend(Request, target, WDF_NO_SEND_OPTIONS)) {
            WdfRequestComplete(Request, WdfRequestGetStatus(Request));
        }
        return;
    }

    EvtIoDefault(Queue, Request);
}

VOID
EvtRequestCompletion(
    _In_ WDFREQUEST Request,
    _In_ WDFIOTARGET Target,
    _In_ PWDF_REQUEST_COMPLETION_PARAMS Params,
    _In_ WDFCONTEXT Context
    )
{
    REQUEST_CONTEXT* requestContext;

    UNREFERENCED_PARAMETER(Target);
    UNREFERENCED_PARAMETER(Context);

    if (NT_SUCCESS(Params->IoStatus.Status)) {
        requestContext = RequestGetContext(Request);
        if (requestContext->Urb != NULL) {
            InspectUrb(requestContext->Urb);
        }
    }

    WdfRequestCompleteWithInformation(
        Request,
        Params->IoStatus.Status,
        Params->IoStatus.Information);
}

VOID
EvtControlDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
    )
{
    NTSTATUS status;
    PVOID buffer;
    size_t length;

    UNREFERENCED_PARAMETER(Queue);
    UNREFERENCED_PARAMETER(InputBufferLength);
    PAGED_CODE();

    if (IoControlCode != IOCTL_VADER4_GET_BATTERY) {
        WdfRequestComplete(Request, STATUS_INVALID_DEVICE_REQUEST);
        return;
    }

    status = WdfRequestRetrieveOutputBuffer(Request, sizeof(VADER4_BATTERY_INFO), &buffer, &length);
    if (!NT_SUCCESS(status)) {
        WdfRequestComplete(Request, status);
        return;
    }

    if (OutputBufferLength < sizeof(VADER4_BATTERY_INFO) || length < sizeof(VADER4_BATTERY_INFO)) {
        WdfRequestComplete(Request, STATUS_BUFFER_TOO_SMALL);
        return;
    }

    WdfSpinLockAcquire(g_Lock);
    RtlCopyMemory(buffer, &g_Info, sizeof(g_Info));
    WdfSpinLockRelease(g_Lock);
    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, sizeof(VADER4_BATTERY_INFO));
}
