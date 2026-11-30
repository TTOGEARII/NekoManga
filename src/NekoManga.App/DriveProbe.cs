using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NekoManga.App;

/// <summary>드라이브 SSD/HDD·NVMe 판별 (Win32 IOCTL 직접 호출)</summary>
/// <remarks>WMI는 외부 DLL이라 빠지면 구성요소 창에서 앱이 죽어 P/Invoke 사용</remarks>
internal static class DriveProbe
{
    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const int StorageAdapterProperty = 1;
    private const int StorageDeviceSeekPenaltyProperty = 7;

    /// <summary>STORAGE_PROPERTY_QUERY (조회 입력)</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;   // 0 = PropertyStandardQuery
        public byte AdditionalParameters;
    }

    /// <summary>DEVICE_SEEK_PENALTY_DESCRIPTOR (탐색 지연 조회 결과)</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    /// <summary>STORAGE_ADAPTER_DESCRIPTOR (어댑터 조회 결과)</summary>
    /// <remarks>BusType은 DWORD 5개 + BOOLEAN 4개 뒤 (오프셋 24)</remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct StorageAdapterDescriptor
    {
        public uint Version;
        public uint Size;
        public uint MaximumTransferLength;
        public uint MaximumPhysicalPages;
        public uint AlignmentMask;
        public byte AdapterUsesPio;
        public byte AdapterScansDown;
        public byte CommandQueueing;
        public byte AcceleratedTransfer;
        public byte BusType;         // 17 = NVMe
        public ushort BusMajorVersion;
        public ushort BusMinorVersion;
        public byte SrbType;
        public byte AddressType;
    }

    /// <summary>Win32 CreateFileW: 파일·장치 핸들 열기</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flags, IntPtr template);

    /// <summary>Win32 DeviceIoControl: 탐색 지연 조회용</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref StoragePropertyQuery inBuffer, int inSize,
        out DeviceSeekPenaltyDescriptor outBuffer, int outSize,
        out int bytesReturned, IntPtr overlapped);

    /// <summary>Win32 DeviceIoControl: 어댑터(버스 종류) 조회용</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        ref StoragePropertyQuery inBuffer, int inSize,
        out StorageAdapterDescriptor outBuffer, int outSize,
        out int bytesReturned, IntPtr overlapped);

    /// <summary>드라이브 문자로 볼륨 핸들을 엶 (조회 전용이라 관리자 권한 불필요)</summary>
    /// <param name="letter">드라이브 문자</param>
    /// <returns>볼륨 핸들</returns>
    public static SafeFileHandle OpenVolume(char letter) =>
        CreateFileW($@"\\.\{letter}:", 0, /*FILE_SHARE_READ|WRITE*/ 3, IntPtr.Zero, /*OPEN_EXISTING*/ 3, 0, IntPtr.Zero);

    /// <summary>탐색 지연이 없는 드라이브(SSD)인지 조회함</summary>
    /// <param name="volume">OpenVolume으로 연 볼륨 핸들</param>
    /// <returns>SSD면 true, HDD면 false, 조회 실패면 null</returns>
    public static bool? HasNoSeekPenalty(SafeFileHandle volume)
    {
        var q = new StoragePropertyQuery { PropertyId = StorageDeviceSeekPenaltyProperty };
        return DeviceIoControl(volume, IoctlStorageQueryProperty,
                   ref q, Marshal.SizeOf<StoragePropertyQuery>(),
                   out DeviceSeekPenaltyDescriptor d, Marshal.SizeOf<DeviceSeekPenaltyDescriptor>(), out _, IntPtr.Zero)
               ? d.IncursSeekPenalty == 0
               : null;
    }

    /// <summary>STORAGE_BUS_TYPE 값을 조회함</summary>
    /// <param name="volume">OpenVolume으로 연 볼륨 핸들</param>
    /// <returns>버스 종류 (17 = NVMe), 조회 실패면 0</returns>
    public static int BusType(SafeFileHandle volume)
    {
        var q = new StoragePropertyQuery { PropertyId = StorageAdapterProperty };
        return DeviceIoControl(volume, IoctlStorageQueryProperty,
                   ref q, Marshal.SizeOf<StoragePropertyQuery>(),
                   out StorageAdapterDescriptor d, Marshal.SizeOf<StorageAdapterDescriptor>(), out _, IntPtr.Zero)
               ? d.BusType
               : 0;
    }
}
