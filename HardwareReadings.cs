using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace DeskLink;

sealed class HardwareReadings
{
    // One atomic snapshot from the separate CPU service. No retained
    // mapping handles or cached temperatures across stop, sleep or crash.
    public static double? CpuTemperature()
    {
        try {
            using var map=MemoryMappedFile.OpenExisting(@"Global\DeskLink.Cpu.1",MemoryMappedFileRights.Read);
            using var data=map.CreateViewAccessor(0,8,MemoryMappedFileAccess.Read);
            return Decode(data.ReadInt64(0),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        } catch(IOException) {return null;}
        catch(UnauthorizedAccessException) {return null;}
    }

    internal static double? Decode(long sample,long now)
    {
        long age=now-(sample>>16),hundredths=sample&65535;
        return age is >=0 and <=8 && hundredths is >0 and <=15000?hundredths/100.0:null;
    }

    // Access is serialised by Bridge. Keep NVML warm between requests.
    const string Library="nvml.dll";
    [StructLayout(LayoutKind.Sequential)]
    struct Utilization { public uint Gpu,Memory; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetTemperature(nint device,uint sensor,out uint value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetUtilizationRates(nint device,out Utilization value);

    bool initialized;
    long retry;
    public void Close()
    {
        if(initialized) {
            initialized=false;
            try {nvmlShutdown();} catch(EntryPointNotFoundException) {}
        }
        retry=0;
    }

    public uint? Gpu(bool usage)
    {
        if(Environment.TickCount64<retry) return null;
        try {
            initialized=initialized || nvmlInit_v2()==0;
            if(initialized && nvmlDeviceGetHandleByIndex_v2(0,out var device)==0) {
                int error;
                if(usage) {
                    error=nvmlDeviceGetUtilizationRates(device,out var sample);
                    if(error==0) return sample.Gpu<=100?sample.Gpu:null;
                } else {
                    error=nvmlDeviceGetTemperature(device,0,out var temp);
                    if(error==0) return temp is >0 and <=150?temp:null;
                }
                if(error==3) return null; // NVML_ERROR_NOT_SUPPORTED for this metric only
            }
        } catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {}
        Close();
        retry=Environment.TickCount64+15000;
        return null;
    }
}
