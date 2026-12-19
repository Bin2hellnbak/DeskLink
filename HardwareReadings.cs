using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace DeskLink;

sealed class HardwareReadings
{
    // Core Temp SDK CORE_TEMP_SHARED_DATA. Drop the reader after each
    // sample so we can't keep stale data alive when the publisher exits.
    public static double? CpuTemperature()
    {
        foreach(string name in new[]{@"Global\CoreTempMappingObject","CoreTempMappingObject"}) {
            try {
                using var map=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.Read);
                using var data=map.CreateViewAccessor(0,2686,MemoryMappedFileAccess.Read);
                return Hottest(data);
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        return null;
    }

    internal static double? Hottest(MemoryMappedViewAccessor data)
    {
        uint cores=data.ReadUInt32(1536),packages=data.ReadUInt32(1540);
        if(cores is 0 or >256 || packages is 0 or >128 || cores*packages>256) return null;
        bool fahrenheit=data.ReadByte(2684)!=0,delta=data.ReadByte(2685)!=0;
        double? max=null;
        for(int i=0;i<cores*packages;i++) {
            double c=data.ReadSingle(1544+4*i);
            if(fahrenheit) c=(c-(delta?0:32))*5/9;
            if(delta) c=data.ReadUInt32(1024+4*(i/cores))-c;
            if(c is >0 and <=150 && (max==null || c>max)) max=c;
        }
        return max is double t?Math.Round(t,1):null;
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
