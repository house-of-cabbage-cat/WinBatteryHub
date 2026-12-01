#pragma once

// Read-only battery snapshot. Percentage is -1 until a Vader 4 Pro
// device-info packet has been observed on an MDL-backed interrupt read.
typedef struct _VADER4_BATTERY_INFO {
    ULONG Version;
    LONG Percentage;
    UCHAR Raw;
    UCHAR DeviceId;
    UCHAR ConnectType;
    UCHAR Flags;
} VADER4_BATTERY_INFO;

#define VADER4_BATTERY_VERSION 1
#define VADER4_BATTERY_FLAG_SEEN 0x1

#define IOCTL_VADER4_GET_BATTERY \
    CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_BUFFERED, FILE_READ_ACCESS)
