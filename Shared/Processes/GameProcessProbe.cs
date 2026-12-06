using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;

namespace MIRAGE.Shared.Processes;

/// <summary>
/// The real <see cref="IProcessProbe"/>. To read a process's exit code after it ended, a handle to it must have been
/// opened while it ran: <see cref="Track"/> keeps a <see cref="Process"/> object with an open handle for every running
/// instance. Errors (no access, process already gone) only make the exit code unknown.
/// </summary>
public sealed class GameProcessProbe : IProcessProbe, IDisposable
{
    private readonly Dictionary<string, Dictionary<int, Process>> m_tracked = new(StringComparer.OrdinalIgnoreCase);

    public bool IsRunning(string p_Name) => GameProcesses.IsRunning(p_Name);

    public void Track(string p_Name)
    {
        if (!m_tracked.TryGetValue(p_Name, out Dictionary<int, Process>? byId))
        {
            byId = [];
            m_tracked[p_Name] = byId;
        }
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(p_Name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
        {
            return;
        }
        foreach (Process process in processes)
        {
            if (byId.ContainsKey(process.Id))
            {
                process.Dispose();
                continue;
            }
            try
            {
                _ = process.Handle;     // opens the handle now, so ExitCode can be read after the end
                byId[process.Id] = process;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                process.Dispose();      // no access (e.g. started with admin rights): exit code stays unknown
            }
        }
    }

    public int? GetExitCode(string p_Name)
    {
        if (!m_tracked.TryGetValue(p_Name, out Dictionary<int, Process>? byId))
        {
            return null;
        }
        int? code = null;
        DateTime last = DateTime.MinValue;
        List<int> ended = [];
        foreach ((int id, Process process) in byId)
        {
            try
            {
                if (!process.HasExited)
                {
                    continue;
                }
                ended.Add(id);
                DateTime exitTime = process.ExitTime;
                if (code == null || exitTime >= last)
                {
                    code = process.ExitCode;
                    last = exitTime;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                ended.Add(id);
            }
        }
        foreach (int id in ended)
        {
            byId[id].Dispose();
            _ = byId.Remove(id);
        }
        return code;
    }

    public void Dispose()
    {
        foreach (Dictionary<int, Process> byId in m_tracked.Values)
        {
            foreach (Process process in byId.Values)
            {
                process.Dispose();
            }
        }
        m_tracked.Clear();
    }
}
