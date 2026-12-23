using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CSharp.RuntimeBinder;

namespace OpsDock.AppLaunchPrototype.Windows;

// Local inventory only. Refresh must be invoked by the visible chooser; no
// model-side catalog enumeration. The only exported model metadata is selected
// app name + fresh grant ID in AppLaunchGrant.Status.
public sealed class WindowsStartAppCatalog : ILocalAppCatalog, ILocalAppInventory
{
    private readonly object gate=new();
    private Dictionary<string,AppTarget> local = new(StringComparer.Ordinal);
    private const int MaximumEntries=512;
    private static readonly string[] Programs=[
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
    private static readonly string WindowsRoot=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string[] StartRoots=[
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)];

    public IReadOnlyList<AppChoice> RefreshLocal(CancellationToken stop=default)
    {
        if(!OperatingSystem.IsWindows())return [];
        var candidates=RegisteredPackages(stop).ToList();
        var seen=new HashSet<string>(candidates.Select(c=>c.Identity),StringComparer.OrdinalIgnoreCase);
        int scanned=0;
        foreach(var root in StartRoots)
        {
            if(candidates.Count>=MaximumEntries||scanned>=1024||stop.IsCancellationRequested)break;
            if(string.IsNullOrEmpty(root)||!Directory.Exists(root))continue;
            try
            {
                foreach(var link in Directory.EnumerateFiles(root,"*.lnk",new EnumerationOptions{RecurseSubdirectories=true,
                    IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=5}))
                {
                    stop.ThrowIfCancellationRequested();
                    if(candidates.Count>=MaximumEntries||++scanned>1024)break;
                    var target=TryShortcut(link);
                    if(target is not null&&seen.Add(target.Identity))candidates.Add(target);
                }
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
        stop.ThrowIfCancellationRequested();
        var next=candidates.OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase)
            .Take(MaximumEntries).ToDictionary(_=>AppLaunchContract.NewId(),c=>c,StringComparer.Ordinal);
        lock(gate)local=next;
        return next.Select(x=>new AppChoice(x.Key,x.Value.Name,x.Value.Kind==AppKind.RegisteredPackage?"Microsoft Store · "+x.Value.Identity:"Приложение · "+x.Value.Identity)).ToArray();
    }
    public async Task<AppTarget?> ResolveLocalAsync(string catalogId,CancellationToken stop)
    {
        AppTarget? selected;
        lock(gate)local.TryGetValue(catalogId,out selected);
        if(selected is null)return null;
        stop.ThrowIfCancellationRequested();
        if(selected.Kind==AppKind.RegisteredPackage)
            return RegisteredPackages(stop).Any(t=>t.Identity==selected.Identity&&t.Name==selected.Name)?selected:null;
        var current=TryShortcut(selected.Shortcut!);
        if(current is null||current.Identity!=selected.Identity||current.Name!=selected.Name)return null;
        await using var file=OpenPinnedExecutable(current.Identity);
        if(file is null)return null;
        string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,stop).ConfigureAwait(false));
        return current with{Sha256=digest};
    }
    internal static IReadOnlyList<AppTarget> RegisteredPackages(CancellationToken stop)
    {
        var result=new List<AppTarget>();
        if(!OperatingSystem.IsWindows())return result;
        object? shell=null,folder=null,items=null;
        try
        {
            var type=Type.GetTypeFromProgID("Shell.Application",throwOnError:true);
            if(type is null)return result;
            shell=Activator.CreateInstance(type);
            if(shell is null)return result;
            folder=((dynamic)shell).NameSpace("shell:AppsFolder"); // fixed known virtual inventory namespace, never remote input
            if(folder is null)return result;
            items=((dynamic)folder).Items();
            if(items is null)return result;
            int count=Math.Min((int)((dynamic)items).Count,MaximumEntries);
            for(int i=0;i<count;i++)
            {
                stop.ThrowIfCancellationRequested();
                object? item=null;
                try
                {
                    item=((dynamic)items).Item(i);
                    if(item is null)continue;
                    var dynamicItem=(dynamic)item;
                    string? name=dynamicItem.Name as string;
                    string? id=dynamicItem.ExtendedProperty("System.AppUserModel.ID") as string;
                    if(!AppLaunchContract.IsPackagedAumid(id))id=dynamicItem.Path as string;
                    if(AppLaunchContract.ValidName(name)&&AppLaunchContract.IsPackagedAumid(id)&&
                        !result.Any(x=>x.Identity==id))
                        result.Add(new(AppKind.RegisteredPackage,name!,id!));
                }
                catch(Exception e)when(e is COMException or InvalidCastException or RuntimeBinderException){}
                finally{Release(item);}
            }
        }
        catch(Exception e)when(e is COMException or InvalidCastException or RuntimeBinderException){}
        finally{Release(items);Release(folder);Release(shell);}
        return result;
    }
    internal static AppTarget? TryShortcut(string link)
    {
        object? com=null;
        try
        {
            if(!Path.IsPathFullyQualified(link)||!link.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||
                !StartRoots.Any(root=>Inside(link,root))||!NoReparse(link))return null;
            // Read only a registered existing shortcut; no shortcut creation,
            // Resolve(), Save(), shell execution, URL, working-directory or args.
            var type=Type.GetTypeFromCLSID(new("00021401-0000-0000-C000-000000000046"),throwOnError:true);
            if(type is null)return null;
            com=Activator.CreateInstance(type);
            if(com is not IShellLinkW shell||com is not IPersistFile persist)return null;
            persist.Load(link,0);
            var target=new StringBuilder(32768);var args=new StringBuilder(32768);
            if(shell.GetPath(target,target.Capacity,IntPtr.Zero,4)<0||shell.GetArguments(args,args.Capacity)<0||args.Length!=0)return null;
            string path=target.ToString();
            if(!Path.IsPathFullyQualified(path)||!AppLaunchContract.IsSafeClassicPath(path,Programs,WindowsRoot)||
                !string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase)||!File.Exists(path)||!NoReparse(path))return null;
            string name=Path.GetFileNameWithoutExtension(link);
            if(!AppLaunchContract.ValidName(name))return null;
            return new(AppKind.ClassicShortcut,name,path,link);
        }
        catch(Exception e)when(e is COMException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {return null;}
        finally{Release(com);}
    }
    private static bool Inside(string path,string root)=>!string.IsNullOrWhiteSpace(root)&&
        string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase)&&
        path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    internal static FileStream? OpenPinnedExecutable(string path)
    {
        if(!AppLaunchContract.IsSafeClassicPath(path,Programs,WindowsRoot)||!NoReparse(path))return null;
        try
        {
            // Hold a read/no-write/no-delete handle while checking fingerprint and
            // starting the exact executable, to frustrate ordinary file swaps.
            var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true);
            if(stream.Length is >0 and <=536870912)return stream;
            stream.Dispose();return null;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return null;}
    }
    private static bool NoReparse(string path)
    {
        try
        {
            for(string? current=path;!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static void Release(object? value){if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}

    // Documented IShellLinkW order through GetArguments. IPersistFile is the
    // standard read-only .lnk loader. Do not call Resolve or shell launch.
    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig]int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder file,int max,IntPtr findData,uint flags);
        [PreserveSig]int GetIDList(out IntPtr id);
        [PreserveSig]int SetIDList(IntPtr id);
        [PreserveSig]int GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder name,int max);
        [PreserveSig]int SetDescription([MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder name,int max);
        [PreserveSig]int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder args,int max);
    }
}

// This class compiles in the isolated Windows project but no test instantiates
// it or launches an actual app. Consumer integration must bind to local chooser.
public sealed class WindowsStartAppLauncher : IAppLauncher
{
    public async Task<IPreparedAppLaunch?> PrepareAsync(AppTarget target,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if(target.Kind==AppKind.RegisteredPackage)
        {
            if(!AppLaunchContract.IsPackagedAumid(target.Identity)||
                !WindowsStartAppCatalog.RegisteredPackages(stop).Any(x=>x.Identity==target.Identity&&x.Name==target.Name))return null;
            return new PackagePrepared(target.Identity);
        }
        if(target.Kind!=AppKind.ClassicShortcut||target.Shortcut is null||!AppLaunchContract.IsId(target.Sha256))return null;
        var actual=WindowsStartAppCatalog.TryShortcut(target.Shortcut);
        if(actual is null||actual.Identity!=target.Identity||actual.Name!=target.Name)return null;
        var pinned=WindowsStartAppCatalog.OpenPinnedExecutable(actual.Identity);
        if(pinned is null)return null;
        try
        {
            var digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(pinned,stop).ConfigureAwait(false));
            stop.ThrowIfCancellationRequested();
            if(!string.Equals(digest,target.Sha256,StringComparison.Ordinal)){pinned.Dispose();return null;}
            return new ClassicPrepared(actual.Identity,pinned);
        }
        catch{pinned.Dispose();throw;}
    }
    private sealed class ClassicPrepared(string exactPath,FileStream pin):IPreparedAppLaunch
    {
        private bool used;
        public bool Dispatch(CancellationToken stop)
        {
            if(used)return false;used=true;
            stop.ThrowIfCancellationRequested();
            // Direct executable, no shell, empty argument list, fixed trusted
            // directory. Do not forward file, URL, environment or shell input.
            using var process=Process.Start(new ProcessStartInfo{FileName=exactPath,UseShellExecute=false,
                WorkingDirectory=Path.GetDirectoryName(exactPath)!});
            return process is not null;
        }
        public void Dispose()=>pin.Dispose();
    }
    private sealed class PackagePrepared(string registeredAumid):IPreparedAppLaunch
    {
        private bool used;
        public bool Dispatch(CancellationToken stop)
        {
            if(used)return false;used=true;
            stop.ThrowIfCancellationRequested();
            object? activator=null;
            try
            {
                var type=Type.GetTypeFromCLSID(new("45BA127D-10A8-46EA-8AB7-56EA9078943C"),throwOnError:true);
                if(type is null)return false;
                activator=Activator.CreateInstance(type);
                if(activator is not IApplicationActivationManager app)return false;
                stop.ThrowIfCancellationRequested();
                return app.ActivateApplication(registeredAumid,null,0,out _)>=0;
            }
            finally{WindowsStartAppCatalog.Release(activator);}
        }
        public void Dispose(){}
    }
    [ComImport,Guid("2e941141-7f97-4756-ba1d-9decde894a3d"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)]string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)]string? args,uint options,out uint processId);
    }
}
