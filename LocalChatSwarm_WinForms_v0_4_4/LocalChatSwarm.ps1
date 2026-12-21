#requires -Version 5.1
<#
.SYNOPSIS
  LocalChat Swarm - supervised multi-chat coordinator for Windows PowerShell + WinForms.
.DESCRIPTION
  Uses explicit user actions for browser selection, prompt pasting, response import,
  patch validation, and patch application. It does not inspect browser DOM or scrape chats.
  Browser input is sent only after a button click. Git operations use the user's local Git.
#>

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
# Windows UI Automation is part of .NET Framework on supported Windows versions.
# Load the assemblies into PowerShell AND explicitly reference them when compiling
# the C# Win32/UIA helper below. Add-Type's C# compiler does not automatically use
# every assembly that PowerShell has loaded into the current runspace.
try {
    Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
    Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
    $script:UiaClientAssemblyPath = [System.Windows.Automation.AutomationElement].Assembly.Location
    $script:UiaTypesAssemblyPath = [System.Windows.Automation.ControlType].Assembly.Location
    if ([string]::IsNullOrWhiteSpace($script:UiaClientAssemblyPath) -or
        [string]::IsNullOrWhiteSpace($script:UiaTypesAssemblyPath)) {
        throw 'Windows UI Automation assembly locations could not be resolved.'
    }
}
catch {
    throw ('Windows UI Automation could not be loaded. This application requires the built-in .NET Framework UIAutomationClient and UIAutomationTypes assemblies. Details: ' + $_.Exception.Message)
}
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    [System.Windows.Forms.MessageBox]::Show('This application must run in STA mode. Use Launch-LocalChatSwarm.cmd.', 'LocalChat Swarm', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    exit 1
}
[System.Windows.Forms.Application]::EnableVisualStyles()

# Win32 helpers: enumerate browser windows and activate a user-selected one.
if (-not ('LocalChatSwarm.NativeWindows' -as [type])) {
    Add-Type -ReferencedAssemblies @($script:UiaClientAssemblyPath, $script:UiaTypesAssemblyPath) -Language CSharp -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace LocalChatSwarm {
  public sealed class WindowItem {
    public IntPtr Handle { get; set; }
    public int ProcessId { get; set; }
    public string ProcessName { get; set; }
    public string Title { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Label { get { return String.Format("{0} | {1} | PID {2} | HWND 0x{3:X}", ProcessName, Title, ProcessId, Handle.ToInt64()); } }
    public override string ToString() { return Label; }
  }
  public static class NativeWindows {
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT {
      public int Length;
      public int Flags;
      public int ShowCmd;
      public POINT MinPosition;
      public POINT MaxPosition;
      public RECT NormalPosition;
    }
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr extra);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    private const byte VK_RETURN = 0x0D;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    private const byte VK_CONTROL = 0x11;
    private const byte VK_V = 0x56;

    // Activate an existing visible browser window without changing its
    // placement, size, maximized state, or Windows Snap layout. In particular,
    // do NOT call ShowWindow(SW_RESTORE): that would undo a snapped/maximized
    // layout. A minimized window is left minimized and must be restored by the
    // user manually before it can be targeted.
    public static bool ActivateWindow(IntPtr hWnd) {
      if (!IsWindow(hWnd)) return false;
      if (IsIconic(hWnd)) return false;
      IntPtr oldForeground = GetForegroundWindow();
      uint targetPid, foregroundPid;
      uint targetThread = GetWindowThreadProcessId(hWnd, out targetPid);
      uint foregroundThread = oldForeground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(oldForeground, out foregroundPid);
      uint currentThread = GetCurrentThreadId();
      bool attachedTarget = false, attachedForeground = false;
      try {
        if (targetThread != 0 && targetThread != currentThread)
          attachedTarget = AttachThreadInput(currentThread, targetThread, true);
        if (foregroundThread != 0 && foregroundThread != currentThread && foregroundThread != targetThread)
          attachedForeground = AttachThreadInput(currentThread, foregroundThread, true);
        // SetForegroundWindow changes only foreground/z-order. It does not
        // move, resize, restore, maximize, or snap the target window.
        SetForegroundWindow(hWnd);
      }
      finally {
        if (attachedForeground) AttachThreadInput(currentThread, foregroundThread, false);
        if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
      }
      return GetForegroundWindow() == hWnd;
    }

    // Locate and focus ChatGPT's actual message composer through Windows UI
    // Automation. This is independent of viewport size, conversation length,
    // browser zoom, and Windows Snap geometry. No mouse input is generated.
    public static bool FocusChatComposer(IntPtr hWnd, out string targetName, out string diagnostic) {
      targetName = "";
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The registered browser window no longer exists."; return false; }
      try {
        AutomationElement root = AutomationElement.FromHandle(hWnd);
        if (root == null) { diagnostic = "Windows UI Automation could not access the browser window."; return false; }

        Condition edit = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        Condition document = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
        Condition custom = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom);
        AutomationElementCollection elements = root.FindAll(
          TreeScope.Descendants, new OrCondition(edit, document, custom));

        AutomationElement best = null;
        int bestScore = Int32.MinValue;
        string bestName = "";
        List<string> seen = new List<string>();

        foreach (AutomationElement element in elements) {
          string name = "";
          string automationId = "";
          string className = "";
          bool enabled = false;
          bool offscreen = true;
          bool focusable = false;
          ControlType type = null;
          try {
            name = element.Current.Name ?? "";
            automationId = element.Current.AutomationId ?? "";
            className = element.Current.ClassName ?? "";
            enabled = element.Current.IsEnabled;
            offscreen = element.Current.IsOffscreen;
            focusable = element.Current.IsKeyboardFocusable;
            type = element.Current.ControlType;
          } catch { continue; }

          if (seen.Count < 18) {
            seen.Add(String.Format("{0} | Name='{1}' | AutomationId='{2}' | Class='{3}' | Focusable={4} | Offscreen={5}",
              type == null ? "Unknown" : type.ProgrammaticName, name, automationId, className, focusable, offscreen));
          }

          if (!enabled || offscreen) continue;
          string lowerName = name.ToLowerInvariant();
          string lowerId = automationId.ToLowerInvariant();
          int score = 0;
          if (type == ControlType.Edit) score += 10;
          else if (type == ControlType.Document) score += 5;
          else if (type == ControlType.Custom) score += 1;
          if (focusable) score += 10;
          if (lowerId == "prompt-textarea") score += 150;
          else if (lowerId.Contains("prompt") || lowerId.Contains("composer")) score += 90;
          if (lowerName == "message chatgpt") score += 140;
          else if (lowerName.Contains("message chatgpt")) score += 130;
          else if (lowerName.Contains("send a message") || lowerName.Contains("ask anything")) score += 120;
          else if (lowerName == "message" || lowerName.Contains("message")) score += 100;
          else if (lowerName.Contains("chatgpt")) score += 70;
          else if (lowerName.Contains("prompt")) score += 60;
          if (score > bestScore) { bestScore = score; best = element; bestName = name; }
        }

        if (best == null || bestScore < 50) {
          diagnostic = "Could not identify ChatGPT's message textbox through Windows UI Automation. " +
            "Make sure the registered window displays an active ChatGPT conversation and the composer is visible.";
          if (seen.Count > 0) diagnostic += Environment.NewLine + "Accessible candidate controls:" + Environment.NewLine + String.Join(Environment.NewLine, seen.ToArray());
          else diagnostic += " No Edit, Document, or Custom controls were exposed by the browser accessibility tree.";
          return false;
        }

        best.SetFocus();
        System.Threading.Thread.Sleep(100);
        targetName = String.IsNullOrWhiteSpace(bestName) ? "ChatGPT message composer" : bestName;
        return true;
      }
      catch (Exception ex) {
        diagnostic = "Windows UI Automation failed while focusing the ChatGPT composer: " + ex.Message;
        return false;
      }
    }

    // Temporary-chat confirmation reads only accessible UI labels, never message
    // content. The URL query parameter is not an official API, so the harness
    // verifies the visible Temporary Chat indicator where the browser exposes it.
    public static bool HasTemporaryChatIndicator(IntPtr hWnd, out string evidence, out string diagnostic) {
      evidence = "";
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The browser window no longer exists."; return false; }
      try {
        AutomationElement root = AutomationElement.FromHandle(hWnd);
        if (root == null) { diagnostic = "UI Automation could not access the browser window."; return false; }
        AutomationElementCollection elements = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        int inspected = 0;
        foreach (AutomationElement element in elements) {
          if (inspected++ > 3500) break;
          try {
            if (element.Current.IsOffscreen) continue;
            ControlType type = element.Current.ControlType;
            if (type != ControlType.Text && type != ControlType.Group) continue;
            string name = element.Current.Name ?? "";
            string lower = name.Trim().ToLowerInvariant();
            if (lower == "temporary chat" || lower == "temporary" ||
                lower.Contains("temporary chat is on") || lower.Contains("temporary chat enabled")) {
              evidence = name;
              return true;
            }
          } catch {}
        }
        diagnostic = "No accessible Temporary Chat indicator was exposed by Firefox UI Automation.";
        return false;
      }
      catch (Exception ex) {
        diagnostic = "Could not inspect the Temporary Chat indicator: " + ex.Message;
        return false;
      }
    }

    // Select the Think option for the next message. On Free, ChatGPT exposes
    // Think as a composer action. Fresh temporary chats start with it off;
    // when state is available, use Toggle/Selection state to avoid double toggles.
    public static bool ConfigureThinkForNextMessage(IntPtr hWnd, bool enabled, out string status, out string diagnostic) {
      status = "";
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The browser window no longer exists."; return false; }
      try {
        AutomationElement root = AutomationElement.FromHandle(hWnd);
        if (root == null) { diagnostic = "UI Automation could not access the browser window."; return false; }
        Condition button = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        Condition menuItem = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem);
        Condition checkBox = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox);
        Condition radioButton = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton);
        Condition custom = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom);
        AutomationElementCollection elements = root.FindAll(TreeScope.Descendants,
          new OrCondition(button, menuItem, checkBox, radioButton, custom));

        AutomationElement candidate = null;
        string candidateName = "";
        int bestScore = Int32.MinValue;
        foreach (AutomationElement element in elements) {
          try {
            if (!element.Current.IsEnabled || element.Current.IsOffscreen) continue;
            string name = (element.Current.Name ?? "").Trim();
            string lower = name.ToLowerInvariant();
            int score = 0;
            if (lower == "think") score = 100;
            else if (lower == "think harder") score = 95;
            else if (lower == "think longer") score = 90;
            else if (lower == "turn on think" || lower == "enable think") score = 110;
            else if (lower == "turn off think" || lower == "disable think") score = 110;
            if (score > bestScore) { bestScore = score; candidate = element; candidateName = name; }
          } catch {}
        }

        if (candidate == null) {
          if (!enabled) { status = "Think OFF (fresh-chat default left unchanged; control not exposed)."; return true; }
          diagnostic = "Could not find an accessible Think button in the ChatGPT composer. No message was sent. You can enable Think manually and retry.";
          return false;
        }

        bool? currentOn = null;
        try {
          object toggleObj;
          if (candidate.TryGetCurrentPattern(TogglePattern.Pattern, out toggleObj)) {
            TogglePattern toggle = (TogglePattern)toggleObj;
            currentOn = toggle.Current.ToggleState == ToggleState.On;
          }
        } catch {}
        if (!currentOn.HasValue) {
          try {
            object selectionObj;
            if (candidate.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selectionObj)) {
              currentOn = ((SelectionItemPattern)selectionObj).Current.IsSelected;
            }
          } catch {}
        }
        // The built-in .NET Framework UIAutomationClient surface does not
        // provide a managed LegacyIAccessiblePattern wrapper on all supported
        // Windows PowerShell 5.1 installations. Use standard TogglePattern
        // and SelectionItemPattern only; if state is unavailable, do not guess.
        string lowerCandidateName = candidateName.ToLowerInvariant();
        if (!currentOn.HasValue && (lowerCandidateName.Contains("turn off") || lowerCandidateName.Contains("disable"))) currentOn = true;
        if (!currentOn.HasValue && (lowerCandidateName.Contains("turn on") || lowerCandidateName.Contains("enable"))) currentOn = false;

        if (currentOn.HasValue && currentOn.Value == enabled) {
          status = "Think " + (enabled ? "ON" : "OFF") + " (already in requested state).";
          return true;
        }
        if (!currentOn.HasValue && !enabled) {
          // A newly opened Temporary Chat defaults to normal/Instant mode. If
          // the accessibility provider does not expose a selected state, do
          // not click the control speculatively; that could enable Think.
          status = "Think OFF assumed for fresh chat (selection state not exposed; left untouched).";
          return true;
        }

        try {
          object actionPattern;
          if (candidate.TryGetCurrentPattern(TogglePattern.Pattern, out actionPattern)) {
            ((TogglePattern)actionPattern).Toggle();
          }
          else if (candidate.TryGetCurrentPattern(SelectionItemPattern.Pattern, out actionPattern)) {
            SelectionItemPattern selection = (SelectionItemPattern)actionPattern;
            if (enabled) selection.Select(); else selection.RemoveFromSelection();
          }
          else if (candidate.TryGetCurrentPattern(InvokePattern.Pattern, out actionPattern)) {
            // A generic button named "Think" may open a menu rather than toggle
            // the setting. Only invoke without a readable current state when the
            // accessible label explicitly describes the requested action.
            bool explicitOnAction = lowerCandidateName.Contains("turn on") || lowerCandidateName.Contains("enable");
            bool explicitOffAction = lowerCandidateName.Contains("turn off") || lowerCandidateName.Contains("disable");
            if (!currentOn.HasValue && !((enabled && explicitOnAction) || (!enabled && explicitOffAction))) {
              diagnostic = "The Think control is exposed, but its selected state and action are not clear enough to change safely. No prompt was pasted or sent.";
              return false;
            }
            ((InvokePattern)actionPattern).Invoke();
          }
          else {
            diagnostic = "The Think control was found but exposes no supported UI Automation action.";
            return false;
          }
          System.Threading.Thread.Sleep(180);
          bool? finalOn = null;
          try {
            object verifyObj;
            if (candidate.TryGetCurrentPattern(TogglePattern.Pattern, out verifyObj))
              finalOn = ((TogglePattern)verifyObj).Current.ToggleState == ToggleState.On;
          } catch {}
          if (!finalOn.HasValue) {
            try {
              object verifySelectionObj;
              if (candidate.TryGetCurrentPattern(SelectionItemPattern.Pattern, out verifySelectionObj))
                finalOn = ((SelectionItemPattern)verifySelectionObj).Current.IsSelected;
            } catch {}
          }
          // Verification uses the standard TogglePattern and
          // SelectionItemPattern APIs above. No legacy wrapper dependency.
          if (finalOn.HasValue && finalOn.Value != enabled) {
            diagnostic = "The Think control action completed, but UI Automation reports the opposite state. No prompt was pasted or sent.";
            return false;
          }
          if (!finalOn.HasValue && !(lowerCandidateName.Contains("turn on") || lowerCandidateName.Contains("enable") || lowerCandidateName.Contains("turn off") || lowerCandidateName.Contains("disable"))) {
            diagnostic = "The Think control was activated, but its resulting state cannot be verified. No prompt was pasted or sent.";
            return false;
          }
          status = "Think " + (enabled ? "ON" : "OFF") + " verified/requested via UI Automation (" + candidateName + ").";
          return true;
        }
        catch (Exception ex) {
          diagnostic = "Could not change the Think setting: " + ex.Message;
          return false;
        }
      }
      catch (Exception ex) {
        diagnostic = "UI Automation failed while setting Think: " + ex.Message;
        return false;
      }
    }

    // Send Ctrl+V only when the requested browser is still the foreground
    // window. FocusChatComposer must have succeeded immediately beforehand.
    public static bool SendPasteToForeground(IntPtr hWnd) {
      if (!IsWindow(hWnd) || GetForegroundWindow() != hWnd) return false;
      keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
      System.Threading.Thread.Sleep(25);
      keybd_event(VK_V, 0, 0, UIntPtr.Zero);
      System.Threading.Thread.Sleep(35);
      keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
      keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
      return GetForegroundWindow() == hWnd;
    }

    // Send a real Enter key press only when the requested browser is still the
    // foreground window. The UIA-focused composer receives the key; no mouse.
    public static bool SendEnterToForeground(IntPtr hWnd) {
      if (!IsWindow(hWnd) || GetForegroundWindow() != hWnd) return false;
      keybd_event(VK_RETURN, 0, 0, UIntPtr.Zero);
      System.Threading.Thread.Sleep(35);
      keybd_event(VK_RETURN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
      return GetForegroundWindow() == hWnd;
    }

    // Verify that ChatGPT accepted a submitted prompt before the coordinator
    // advances to another agent. This reads only composer state and known send
    // error/status labels exposed by Windows UI Automation; it does not scrape
    // assistant responses or inspect page source/DOM.
    private static bool TryReadComposerText(AutomationElement root, out bool supported, out string value) {
      supported = false;
      value = "";
      try {
        Condition edit = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        Condition document = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
        Condition custom = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom);
        AutomationElementCollection elements = root.FindAll(TreeScope.Descendants, new OrCondition(edit, document, custom));
        AutomationElement best = null;
        int bestScore = Int32.MinValue;
        foreach (AutomationElement element in elements) {
          try {
            if (!element.Current.IsEnabled || element.Current.IsOffscreen) continue;
            ControlType type = element.Current.ControlType;
            string name = (element.Current.Name ?? "").ToLowerInvariant();
            string id = (element.Current.AutomationId ?? "").ToLowerInvariant();
            int score = type == ControlType.Edit ? 10 : (type == ControlType.Document ? 5 : 1);
            if (id == "prompt-textarea") score += 150;
            else if (id.Contains("prompt") || id.Contains("composer")) score += 90;
            if (name.Contains("message chatgpt") || name.Contains("ask anything") || name.Contains("send a message")) score += 100;
            if (element.Current.IsKeyboardFocusable) score += 10;
            if (score > bestScore) { best = element; bestScore = score; }
          } catch {}
        }
        if (best == null || bestScore < 20) return false;
        object patternObject;
        if (best.TryGetCurrentPattern(ValuePattern.Pattern, out patternObject)) {
          value = ((ValuePattern)patternObject).Current.Value ?? "";
          supported = true;
          return true;
        }
        if (best.TryGetCurrentPattern(TextPattern.Pattern, out patternObject)) {
          value = ((TextPattern)patternObject).DocumentRange.GetText(8192) ?? "";
          supported = true;
          return true;
        }
      } catch {}
      return false;
    }

    public static bool WaitForComposerPopulated(IntPtr hWnd, string expectedPrefix, int timeoutMs, out string status, out string diagnostic) {
      status = "";
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The registered browser window no longer exists."; return false; }
      DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1000, timeoutMs));
      bool everReadable = false;
      while (DateTime.UtcNow < deadline) {
        if (GetForegroundWindow() != hWnd) {
          diagnostic = "The browser lost foreground focus while verifying the paste.";
          return false;
        }
        try {
          AutomationElement root = AutomationElement.FromHandle(hWnd);
          if (root == null) { diagnostic = "UI Automation could not inspect the composer after paste."; return false; }
          bool supported;
          string value;
          TryReadComposerText(root, out supported, out value);
          if (supported) {
            everReadable = true;
            string actual = (value ?? "").TrimStart();
            string prefix = (expectedPrefix ?? "").Trim();
            if (prefix.Length > 48) prefix = prefix.Substring(0, 48);
            if (!String.IsNullOrWhiteSpace(actual) &&
                (String.IsNullOrWhiteSpace(prefix) || actual.StartsWith(prefix, StringComparison.Ordinal))) {
              status = "Composer contains the expected prompt prefix (" + actual.Length + "+ readable characters).";
              return true;
            }
          }
        } catch (Exception ex) {
          diagnostic = "UI Automation failed while verifying pasted text: " + ex.Message;
          return false;
        }
        System.Threading.Thread.Sleep(200);
      }
      if (everReadable) diagnostic = "The message composer did not contain the expected prompt text after Ctrl+V. Enter was not sent.";
      else diagnostic = "Firefox did not expose a readable composer value through UI Automation, so the harness cannot safely verify the paste. Enter was not sent.";
      return false;
    }

    private static bool FindKnownSendError(AutomationElement root, out string errorText) {
      errorText = "";
      try {
        Condition text = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
        Condition group = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group);
        Condition status = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.StatusBar);
        AutomationElementCollection elements = root.FindAll(TreeScope.Descendants, new OrCondition(text, group, status));
        int inspected = 0;
        foreach (AutomationElement element in elements) {
          if (inspected++ > 1800) break;
          try {
            if (element.Current.IsOffscreen) continue;
            string name = (element.Current.Name ?? "").Trim();
            string lower = name.ToLowerInvariant();
            if (lower.Contains("message you submitted was too long") ||
                lower.Contains("message is too long") ||
                lower.Contains("please edit and resubmit") ||
                lower.Contains("failed to send") ||
                lower.Contains("something went wrong")) {
              errorText = name;
              return true;
            }
          } catch {}
        }
      } catch {}
      return false;
    }

    private static bool HasGeneratingIndicator(AutomationElement root) {
      try {
        Condition button = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        AutomationElementCollection elements = root.FindAll(TreeScope.Descendants, button);
        int inspected = 0;
        foreach (AutomationElement element in elements) {
          if (inspected++ > 1000) break;
          try {
            if (element.Current.IsOffscreen) continue;
            string name = (element.Current.Name ?? "").Trim().ToLowerInvariant();
            if (name.Contains("stop generating") || name.Contains("stop response") || name.Contains("stop streaming")) return true;
          } catch {}
        }
      } catch {}
      return false;
    }

    public static bool WaitForMessageSubmission(IntPtr hWnd, int timeoutMs, out string status, out string diagnostic) {
      status = "";
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The registered browser window no longer exists."; return false; }
      DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1000, timeoutMs));
      DateTime emptySince = DateTime.MinValue;
      bool composerReadable = false;
      string lastComposerValue = "";
      while (DateTime.UtcNow < deadline) {
        if (GetForegroundWindow() != hWnd) {
          diagnostic = "The browser lost foreground focus while verifying submission. Inspect the chat before retrying.";
          return false;
        }
        try {
          AutomationElement root = AutomationElement.FromHandle(hWnd);
          if (root == null) { diagnostic = "UI Automation could not inspect the browser after Enter."; return false; }
          string knownError;
          if (FindKnownSendError(root, out knownError)) {
            diagnostic = "ChatGPT reported a send error: " + knownError;
            return false;
          }
          if (HasGeneratingIndicator(root)) {
            status = "ChatGPT exposed its Stop generating control; message acceptance verified.";
            return true;
          }
          bool supported;
          string currentValue;
          if (TryReadComposerText(root, out supported, out currentValue)) {
            composerReadable = supported;
            lastComposerValue = currentValue;
            if (supported && String.IsNullOrWhiteSpace(currentValue)) {
              if (emptySince == DateTime.MinValue) emptySince = DateTime.UtcNow;
              if ((DateTime.UtcNow - emptySince).TotalMilliseconds >= 1800) {
                // Recheck known errors after the composer has cleared, because
                // server-side length rejection can arrive shortly after Enter.
                if (FindKnownSendError(root, out knownError)) {
                  diagnostic = "ChatGPT rejected the message: " + knownError;
                  return false;
                }
                status = "Composer cleared and remained empty; message submission verified.";
                return true;
              }
            } else {
              emptySince = DateTime.MinValue;
            }
          }
        } catch (Exception ex) {
          diagnostic = "UI Automation submission verification failed: " + ex.Message;
          return false;
        }
        System.Threading.Thread.Sleep(250);
      }
      if (composerReadable && !String.IsNullOrWhiteSpace(lastComposerValue)) {
        diagnostic = "The message composer still contains text after Enter. ChatGPT may not have accepted the prompt (it may be too long or the send action may not have fired). The harness stopped before advancing to another agent. Inspect the browser and edit/resend manually if needed.";
      } else {
        diagnostic = "Enter was sent, but the browser did not expose a verifiable cleared composer or generation status. The harness stopped to avoid silently skipping or duplicating a message. Inspect the browser before retrying.";
      }
      return false;
    }

    // Explicit one-click dashboard operation. Unlike normal activation, this
    // method is intentionally allowed to restore, move, and resize browser
    // windows. SetWindowPlacement uses SW_SHOWNOACTIVATE so snapped/minimized
    // windows are normalized without stealing focus; SetWindowPos then tiles
    // them inside the supplied monitor work area. Z-order is preserved.
    public static bool ArrangeWindow(IntPtr hWnd, int x, int y, int width, int height, out string diagnostic) {
      diagnostic = "";
      if (!IsWindow(hWnd)) { diagnostic = "The browser window no longer exists."; return false; }
      if (width < 180 || height < 140) { diagnostic = "The calculated dashboard cell is too small."; return false; }

      WINDOWPLACEMENT placement = new WINDOWPLACEMENT();
      placement.Length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
      if (!GetWindowPlacement(hWnd, ref placement)) {
        diagnostic = "GetWindowPlacement failed: " + Marshal.GetLastWin32Error();
        return false;
      }

      // SW_SHOWNOACTIVATE (4) brings minimized/maximized windows into a normal
      // visible state without activating them. The following SetWindowPos
      // applies the exact dashboard rectangle without changing z-order.
      placement.Flags = 0;
      placement.ShowCmd = 4;
      if (!SetWindowPlacement(hWnd, ref placement)) {
        diagnostic = "SetWindowPlacement failed: " + Marshal.GetLastWin32Error();
        return false;
      }

      const uint SWP_NOZORDER = 0x0004;
      const uint SWP_NOACTIVATE = 0x0010;
      const uint SWP_NOOWNERZORDER = 0x0200;
      const uint SWP_SHOWWINDOW = 0x0040;
      if (!SetWindowPos(hWnd, IntPtr.Zero, x, y, width, height,
          SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW)) {
        diagnostic = "SetWindowPos failed: " + Marshal.GetLastWin32Error();
        return false;
      }
      return true;
    }

    public static List<WindowItem> GetVisibleWindows() {
      var result = new List<WindowItem>();
      EnumWindows(delegate(IntPtr hWnd, IntPtr lParam) {
        if (!IsWindowVisible(hWnd)) return true;
        var sb = new StringBuilder(1024);
        int len = GetWindowText(hWnd, sb, sb.Capacity);
        if (len <= 0) return true;
        uint pid;
        GetWindowThreadProcessId(hWnd, out pid);
        string pname = "Unknown";
        try { pname = Process.GetProcessById((int)pid).ProcessName; } catch {}
        RECT bounds;
        int left = 0, top = 0, width = 0, height = 0;
        if (GetWindowRect(hWnd, out bounds)) {
          left = bounds.Left; top = bounds.Top;
          width = bounds.Right - bounds.Left; height = bounds.Bottom - bounds.Top;
        }
        result.Add(new WindowItem { Handle = hWnd, ProcessId = (int)pid, ProcessName = pname, Title = sb.ToString(), Left = left, Top = top, Width = width, Height = height });
        return true;
      }, IntPtr.Zero);
      return result;
    }
  }
}
'@
}

$script:ProjectRoot = ''
$script:DataRoot = ''
$script:InboxRoot = ''
$script:PatchRoot = ''
$script:SharedRoot = ''
$script:StateFile = ''
$script:CurrentPrompt = ''
$script:LatestPatchFile = ''
$script:LastLeadResponse = ''
$script:RegisteredWindows = @{}
$script:Responses = @{}
$script:MaxWorkers = 24
$script:Roles = @('Lead') + @(1..$script:MaxWorkers | ForEach-Object { "Worker $_" }) + @('Merge Manager')
$script:SelectedWindowItems = @()
$script:Form = $null
$script:FirefoxPath = ''
$script:LatestLeadPlan = $null
$script:PlannedWorkerCount = 0
$script:RoleThinkModes = @{}
$script:SubmittedWorkerPrompts = @{}
$script:WorkerSourceContexts = @{}
$script:WorkerSourcePaths = @{}
$script:WorkerFileRequests = @{}
$script:WorkerFileRequestRounds = @{}
$script:LeadSkippedFileRequests = @()
$script:TemporaryModeManuallyApproved = $false
$script:TemporaryChatStatus = @{}
$script:TemporaryAgentsManuallyConfirmed = $false
$script:TemporaryChatUrl = 'https://chatgpt.com/?temporary-chat=true'
$script:ProjectSourceType = 'Local'
$script:GitHubRepositoryUrl = ''
$script:GitHubBranch = ''
$script:GitHubImportRoot = ''
$script:SwarmId = ''
$script:AgentWorkspaceRoot = ''
$script:AgentWorkspaces = @{}
$script:AgentBaselineCommit = ''
$script:AgentRepositoryRoot = ''
$script:AgentProjectRelativePath = ''

function Add-Log {
    param([string]$Message)
    $stamp = Get-Date -Format 'HH:mm:ss'
    if ($script:LogList) {
        [void]$script:LogList.Items.Add("[$stamp] $Message")
        $script:LogList.TopIndex = [Math]::Max(0, $script:LogList.Items.Count - 1)
    }
}

function Show-ErrorMessage {
    param([string]$Message)
    [System.Windows.Forms.MessageBox]::Show($Message, 'LocalChat Swarm', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
}

function Show-InfoMessage {
    param([string]$Message)
    [System.Windows.Forms.MessageBox]::Show($Message, 'LocalChat Swarm', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
}

function Get-SafeName {
    param([string]$Value)
    $name = [IO.Path]::GetFileName($Value.TrimEnd('\','/'))
    if ([string]::IsNullOrWhiteSpace($name)) { $name = 'Project' }
    return ($name -replace '[^A-Za-z0-9._-]', '_')
}

function Ensure-Project {
    if ([string]::IsNullOrWhiteSpace($script:ProjectRoot) -or -not (Test-Path -LiteralPath $script:ProjectRoot -PathType Container)) {
        throw 'Select and open a local project folder first.'
    }
}

function ConvertTo-WindowsCommandLineArgument {
    param([AllowEmptyString()][string]$Argument)
    if ($null -eq $Argument) { $Argument = '' }
    if ($Argument.Length -gt 0 -and $Argument -notmatch '[\s"]') { return $Argument }
    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($ch in $Argument.ToCharArray()) {
        if ($ch -eq [char]92) { $slashes++; continue }
        if ($ch -eq [char]34) {
            if ($slashes -gt 0) { [void]$builder.Append(('\' * (2 * $slashes + 1))) }
            else { [void]$builder.Append('\') }
            [void]$builder.Append('"')
            $slashes = 0
            continue
        }
        if ($slashes -gt 0) { [void]$builder.Append(('\' * $slashes)); $slashes = 0 }
        [void]$builder.Append($ch)
    }
    if ($slashes -gt 0) { [void]$builder.Append(('\' * (2 * $slashes))) }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Invoke-GitCapture {
    <# Invoke Git with stdout/stderr captured as strings. Native stderr must not
       become a terminating PowerShell error when ErrorActionPreference is Stop. #>
    param(
        [Parameter(Mandatory=$true)][string[]]$Arguments,
        [string]$WorkingDirectory = ''
    )
    $git = Get-Command git.exe -ErrorAction SilentlyContinue
    if (-not $git) { $git = Get-Command git -ErrorAction SilentlyContinue }
    if (-not $git -or -not $git.Source) {
        return [pscustomobject]@{ Available=$false; ExitCode=9009; StdOut=''; StdErr='Git for Windows was not found on PATH.'; Output='Git for Windows was not found on PATH.' }
    }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $git.Source
    $psi.Arguments = (($Arguments | ForEach-Object { ConvertTo-WindowsCommandLineArgument ([string]$_) }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    if ($WorkingDirectory -and (Test-Path -LiteralPath $WorkingDirectory -PathType Container)) { $psi.WorkingDirectory = $WorkingDirectory }
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    try {
        if (-not $process.Start()) {
            return [pscustomobject]@{ Available=$true; ExitCode=1; StdOut=''; StdErr='Git process did not start.'; Output='Git process did not start.' }
        }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $stdout = $stdoutTask.Result
        $stderr = $stderrTask.Result
        $combined = @($stdout.TrimEnd(),$stderr.TrimEnd()) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        return [pscustomobject]@{ Available=$true; ExitCode=$process.ExitCode; StdOut=$stdout; StdErr=$stderr; Output=($combined -join "`r`n") }
    }
    catch {
        return [pscustomobject]@{ Available=$true; ExitCode=1; StdOut=''; StdErr=$_.Exception.Message; Output=$_.Exception.Message }
    }
    finally { $process.Dispose() }
}

function Get-GitRepositoryRoot {
    param([string]$Path)
    $result = Invoke-GitCapture -Arguments @('-C',$Path,'rev-parse','--show-toplevel')
    if ($result.Available -and $result.ExitCode -eq 0) {
        return [pscustomobject]@{ IsRepository=$true; Root=$result.StdOut.Trim(); Result=$result }
    }
    return [pscustomobject]@{ IsRepository=$false; Root=''; Result=$result }
}

function Get-AgentRepositoryInfo {
    param([string]$Path = '')
    if ([string]::IsNullOrWhiteSpace($Path)) { $Path = $script:ProjectRoot }
    $repo = Get-GitRepositoryRoot -Path $Path
    if (-not $repo.IsRepository) {
        return [pscustomobject]@{ IsRepository=$false; RepositoryRoot=''; ProjectRelativePath=''; Commit=''; Branch=''; SourceUrl=$script:GitHubRepositoryUrl }
    }
    $repoRoot = (Resolve-Path -LiteralPath $repo.Root).Path.TrimEnd('\')
    $projectPath = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\')
    $repoPrefix = $repoRoot.TrimEnd('\') + '\'
    if ($projectPath.Equals($repoRoot,[StringComparison]::OrdinalIgnoreCase)) {
        $projectRelative = ''
    }
    elseif ($projectPath.StartsWith($repoPrefix,[StringComparison]::OrdinalIgnoreCase)) {
        $projectRelative = $projectPath.Substring($repoPrefix.Length)
    }
    else {
        throw "Active project root '$projectPath' is not inside its Git repository '$repoRoot'."
    }
    $head = Invoke-GitCapture -Arguments @('-C',$repoRoot,'rev-parse','HEAD')
    if ($head.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($head.StdOut)) {
        throw "Could not identify the imported repository HEAD: $($head.Output)"
    }
    $branchResult = Invoke-GitCapture -Arguments @('-C',$repoRoot,'branch','--show-current')
    $branch = if ($branchResult.ExitCode -eq 0) { $branchResult.StdOut.Trim() } else { '' }
    $statusResult = Invoke-GitCapture -Arguments @('-C',$repoRoot,'status','--porcelain')
    if ($statusResult.ExitCode -ne 0) { throw "Could not verify source repository status before creating agent clones: $($statusResult.Output)" }
    return [pscustomobject]@{
        IsRepository=$true
        RepositoryRoot=$repoRoot
        ProjectRelativePath=$projectRelative
        Commit=$head.StdOut.Trim()
        Branch=$branch
        WorkingTreeStatus=$statusResult.StdOut.Trim()
        SourceUrl=$script:GitHubRepositoryUrl
    }
}

function Initialize-SwarmWorkspaceSet {
    $script:SwarmId = (Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + ([Guid]::NewGuid().ToString('N').Substring(0,8))
    $script:AgentWorkspaceRoot = Join-Path $script:DataRoot (Join-Path 'agent-workspaces' $script:SwarmId)
    $script:AgentWorkspaces = @{}
    $script:AgentBaselineCommit = ''
    $script:AgentRepositoryRoot = ''
    $script:AgentProjectRelativePath = ''
    [void](New-Item -ItemType Directory -Path $script:AgentWorkspaceRoot -Force)
    Add-Log "Created isolated agent workspace set for swarm $($script:SwarmId)."
}

function Ensure-AgentWorkspace {
    param([Parameter(Mandatory=$true)][string]$Role)
    Ensure-Project
    if (-not $script:AgentWorkspaceRoot -or -not (Test-Path -LiteralPath $script:AgentWorkspaceRoot -PathType Container)) {
        Initialize-SwarmWorkspaceSet
    }
    if ($script:AgentWorkspaces.ContainsKey($Role)) {
        $existing = $script:AgentWorkspaces[$Role]
        if (Test-Path -LiteralPath $existing.ProjectRoot -PathType Container) { return $existing }
    }

    $repoInfo = Get-AgentRepositoryInfo -Path $script:ProjectRoot
    if (-not $repoInfo.IsRepository) {
        # Local non-Git folders remain supported. There is no immutable Git
        # revision to clone, so use the user-selected folder as a read-only
        # source broker and state this limitation explicitly in the prompt.
        $workspace = [pscustomobject]@{
            Role=$Role; RepositoryRoot=''; ProjectRoot=$script:ProjectRoot
            Commit='(no Git repository)'; Branch=''; IsIsolated=$false
            IsClone=$false; SourceUrl=$script:GitHubRepositoryUrl
        }
        $script:AgentWorkspaces[$Role] = $workspace
        Add-Log "$Role uses the selected local folder; isolated per-agent Git clone is unavailable because this folder is not a Git repository."
        return $workspace
    }

    if (-not [string]::IsNullOrWhiteSpace($repoInfo.WorkingTreeStatus)) {
        throw "The canonical repository has uncommitted changes. Per-agent clones are created from committed HEAD $($repoInfo.Commit), so they would otherwise omit local edits. Commit or stash the changes, or re-import a clean GitHub snapshot, before starting a new swarm."
    }
    if ($script:AgentBaselineCommit -and $script:AgentBaselineCommit -ne $repoInfo.Commit) {
        throw "The imported repository HEAD changed during this swarm. Existing agent clones are pinned to $($script:AgentBaselineCommit), but the project now reports $($repoInfo.Commit). Start a new swarm to avoid mixing revisions."
    }
    $script:AgentBaselineCommit = $repoInfo.Commit
    $script:AgentRepositoryRoot = $repoInfo.RepositoryRoot
    $script:AgentProjectRelativePath = $repoInfo.ProjectRelativePath

    $safeRole = Get-SafeName $Role
    $roleFolder = Join-Path $script:AgentWorkspaceRoot $safeRole
    $agentRepoRoot = Join-Path $roleFolder 'repo'
    if (Test-Path -LiteralPath $agentRepoRoot -PathType Container) {
        $existingHead = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'rev-parse','HEAD')
        if ($existingHead.ExitCode -eq 0 -and $existingHead.StdOut.Trim() -eq $repoInfo.Commit) {
            $existingRemotes = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote')
            if ($existingRemotes.ExitCode -ne 0) { throw "Could not verify remotes in the existing $Role clone: $($existingRemotes.Output)" }
            foreach ($remoteName in @($existingRemotes.StdOut -split '\r?\n' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })) {
                $removeExistingRemote = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote','remove',$remoteName.Trim())
                if ($removeExistingRemote.ExitCode -ne 0) { throw "Could not remove remote '$($remoteName.Trim())' from existing $Role clone: $($removeExistingRemote.Output)" }
            }
            $verifiedExistingRemotes = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote')
            if ($verifiedExistingRemotes.ExitCode -ne 0 -or -not [string]::IsNullOrWhiteSpace($verifiedExistingRemotes.StdOut)) { throw "Existing $Role clone still has a configured remote." }
            $agentProjectRoot = if ($repoInfo.ProjectRelativePath) { Join-Path $agentRepoRoot $repoInfo.ProjectRelativePath } else { $agentRepoRoot }
            if (Test-Path -LiteralPath $agentProjectRoot -PathType Container) {
                $workspace = [pscustomobject]@{
                    Role=$Role; RepositoryRoot=$agentRepoRoot; ProjectRoot=$agentProjectRoot
                    Commit=$repoInfo.Commit; Branch=$repoInfo.Branch; IsIsolated=$true
                    IsClone=$true; SourceUrl=$repoInfo.SourceUrl
                }
                $script:AgentWorkspaces[$Role] = $workspace
                $reuseManifestPath = Join-Path $roleFolder 'workspace.json'
                if (-not (Test-Path -LiteralPath $reuseManifestPath)) {
                    $reuseManifest = [pscustomobject]@{ SwarmId=$script:SwarmId; Role=$Role; RepositoryReference=$repoInfo.SourceUrl; OriginalBranch=$repoInfo.Branch; PinnedCommit=$repoInfo.Commit; RepositoryRoot=$agentRepoRoot; ActiveProjectRoot=$agentProjectRoot; RemoteConfigured=$false; CreatedAt=(Get-Date).ToString('o') }
                    $reuseManifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $reuseManifestPath -Encoding UTF8
                }
                return $workspace
            }
        }
        Remove-Item -LiteralPath $roleFolder -Recurse -Force -ErrorAction SilentlyContinue
    }
    [void](New-Item -ItemType Directory -Path $roleFolder -Force)

    Add-Log "Creating dedicated local clone for $Role at pinned commit $($repoInfo.Commit.Substring(0,[Math]::Min(12,$repoInfo.Commit.Length)))."
    $clone = Invoke-GitCapture -Arguments @('clone','--no-hardlinks','--no-checkout',$repoInfo.RepositoryRoot,$agentRepoRoot)
    if ($clone.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $agentRepoRoot '.git'))) {
        throw "Could not create isolated local clone for $Role. $($clone.Output)"
    }
    $checkout = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'checkout','--detach',$repoInfo.Commit)
    if ($checkout.ExitCode -ne 0) {
        throw "Could not pin $Role's clone to imported commit $($repoInfo.Commit). $($checkout.Output)"
    }
    # Agent clones deliberately have no remote configured. They are isolated,
    # one-time source snapshots; only the harness's integration project retains
    # the original remote/provenance. This prevents accidental fetch/push use.
    $remoteList = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote')
    if ($remoteList.ExitCode -ne 0) { throw "Could not inspect remotes in $Role's isolated clone: $($remoteList.Output)" }
    foreach ($remoteName in @($remoteList.StdOut -split '\r?\n' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })) {
        $removeRemote = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote','remove',$remoteName.Trim())
        if ($removeRemote.ExitCode -ne 0) { throw "Could not remove remote '$($remoteName.Trim())' from $Role's isolated clone: $($removeRemote.Output)" }
    }
    $remotesAfter = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'remote')
    if ($remotesAfter.ExitCode -ne 0 -or -not [string]::IsNullOrWhiteSpace($remotesAfter.StdOut)) {
        throw "$Role's isolated clone still has configured remotes. Agent clones must be offline source snapshots."
    }
    $verify = Invoke-GitCapture -Arguments @('-C',$agentRepoRoot,'rev-parse','HEAD')
    if ($verify.ExitCode -ne 0 -or $verify.StdOut.Trim() -ne $repoInfo.Commit) {
        throw "$Role's isolated clone does not match the pinned imported commit. Expected $($repoInfo.Commit); got $($verify.StdOut.Trim())."
    }
    $agentProjectRoot = if ($repoInfo.ProjectRelativePath) { Join-Path $agentRepoRoot $repoInfo.ProjectRelativePath } else { $agentRepoRoot }
    if (-not (Test-Path -LiteralPath $agentProjectRoot -PathType Container)) {
        throw "The active project subfolder '$($repoInfo.ProjectRelativePath)' is missing from $Role's clone."
    }
    $workspace = [pscustomobject]@{
        Role=$Role; RepositoryRoot=$agentRepoRoot; ProjectRoot=$agentProjectRoot
        Commit=$repoInfo.Commit; Branch=$repoInfo.Branch; IsIsolated=$true
        IsClone=$true; SourceUrl=$repoInfo.SourceUrl
    }
    $script:AgentWorkspaces[$Role] = $workspace
    $manifestPath = Join-Path $roleFolder 'workspace.json'
    $manifest = [pscustomobject]@{
        SwarmId = $script:SwarmId
        Role = $Role
        RepositoryReference = $repoInfo.SourceUrl
        OriginalBranch = $repoInfo.Branch
        PinnedCommit = $repoInfo.Commit
        RepositoryRoot = $agentRepoRoot
        ActiveProjectRoot = $agentProjectRoot
        RemoteConfigured = $false
        CreatedAt = (Get-Date).ToString('o')
    }
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
    Add-Log ("Dedicated clone ready for {0}: {1} | commit {2} | active root {3} | remote disabled." -f $Role,$agentRepoRoot,$repoInfo.Commit,$agentProjectRoot)
    return $workspace
}

function Get-AgentWorkspaceDescription {
    param([Parameter(Mandatory=$true)][string]$Role)
    $workspace = Ensure-AgentWorkspace -Role $Role
    if ($workspace.IsClone) {
        return @"
Dedicated one-time local repository clone for this agent: $($workspace.RepositoryRoot)
Agent checkout HEAD: $($workspace.Commit)
Original branch: $($workspace.Branch)
Active project root inside this clone: $($workspace.ProjectRoot)
This clone has no remote configured and is pinned to the same imported snapshot as every other agent. You cannot directly access this Windows path from the chat. When you need source, request exact project-relative files with SWARM_NEED_FILES; the harness retrieves them from YOUR dedicated clone, not another agent's workspace. Do not ask for uploads or attempt to clone/fetch a newer repository.
"@
    }
    return @"
Dedicated source folder for this agent: $($workspace.ProjectRoot)
This local folder is shared because no Git repository was available to clone. The harness reads requested paths from this selected project folder. You cannot directly access the Windows path from the chat; use SWARM_NEED_FILES for exact source requests.
"@
}

function Get-AgentWorkspace {
    param([Parameter(Mandatory=$true)][string]$Role)
    return (Ensure-AgentWorkspace -Role $Role)
}

function Initialize-Project {
    param([string]$Path,[ValidateSet('Local','GitHub')][string]$SourceType='Local',[string]$RepositoryUrl='',[string]$Branch='')
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw 'Choose an existing local project folder.'
    }
    $script:ProjectRoot = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\')
    $script:ProjectSourceType = $SourceType
    $script:GitHubRepositoryUrl = if ($SourceType -eq 'GitHub') { $RepositoryUrl } else { '' }
    $script:GitHubBranch = if ($SourceType -eq 'GitHub') { $Branch } else { '' }
    $script:GitHubImportRoot = if ($SourceType -eq 'GitHub') { $script:ProjectRoot } else { '' }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hashBytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($script:ProjectRoot.ToLowerInvariant())) } finally { $sha.Dispose() }
    $hash = ([BitConverter]::ToString($hashBytes) -replace '-', '').Substring(0,12)
    $slug = (Get-SafeName $script:ProjectRoot) + '_' + $hash
    $script:DataRoot = Join-Path $env:LOCALAPPDATA (Join-Path 'LocalChatSwarm\Projects' $slug)
    $script:InboxRoot = Join-Path $script:DataRoot 'inbox'
    $script:PatchRoot = Join-Path $script:DataRoot 'patches'
    # Keep harness state outside imported GitHub snapshots so the final export
    # contains only project files and accepted code changes, not swarm metadata.
    if ($SourceType -eq 'GitHub') { $script:SharedRoot = Join-Path $script:DataRoot 'swarm-share' }
    else { $script:SharedRoot = Join-Path $script:ProjectRoot 'swarm-share' }
    $script:StateFile = Join-Path $script:SharedRoot 'state.md'
    foreach ($dir in @($script:DataRoot,$script:InboxRoot,$script:PatchRoot,$script:SharedRoot)) {
        [void](New-Item -ItemType Directory -Path $dir -Force)
    }
    if (-not (Test-Path -LiteralPath $script:StateFile)) {
        $initialState = @'
# Shared Swarm State

## Project overview
Describe the project and its current architecture here.

## Current baseline
Record the branch, commit, and build status here.

## Accepted decisions
- (Add decisions after reviewing and applying changes.)

## Active work
- (Keep active assignments and ownership here.)

## Known issues
- (Record confirmed outstanding issues here.)
'@
        $initialState | Set-Content -LiteralPath $script:StateFile -Encoding UTF8
    }
    $script:Responses = @{}
    $script:LastLeadResponse = ''
    $script:LatestPatchFile = ''
    $script:CurrentPrompt = ''
    $script:WorkerSourceContexts = @{}
    $script:WorkerSourcePaths = @{}
    $script:WorkerFileRequests = @{}
    $script:WorkerFileRequestRounds = @{}
    $script:LeadSkippedFileRequests = @()
    $script:SwarmId = ''
    $script:AgentWorkspaceRoot = ''
    $script:AgentWorkspaces = @{}
    $script:AgentBaselineCommit = ''
    $script:AgentRepositoryRoot = ''
    $script:AgentProjectRelativePath = ''
    $txtProject.Text = $script:ProjectRoot
    $sourceLabel = if ($SourceType -eq 'GitHub') { "GitHub snapshot: $RepositoryUrl" } else { 'Local folder' }
    $lblProjectStatus.Text = "Open ($sourceLabel): $($script:ProjectRoot)"
    if ($btnGitPull) { $btnGitPull.Enabled = ($SourceType -ne 'GitHub') }
    if ($btnGitPush) { $btnGitPush.Enabled = ($SourceType -ne 'GitHub') }
    Add-Log "Project opened ($sourceLabel): $($script:ProjectRoot)"
    Add-Log "Local inbox: $($script:InboxRoot)"
    Add-Log "Shared state: $($script:StateFile)"
    $gitCheck = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if ($gitCheck.IsRepository) {
        Add-Log "Git repository: $($gitCheck.Root)"
    }
    elseif (-not $gitCheck.Result.Available) {
        Add-Log 'Git not found. Project research and prompt generation still work; Git-based patch validation/application is unavailable.'
    }
    else {
        Add-Log 'No Git repository detected. This is allowed for research and swarm planning; Git-based patch validation/application will require a local Git repository or a GitHub import.'
    }
}

function Get-GitBaselineText {
    param([string]$Path = '')
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($Path)) { $Path = $script:ProjectRoot }
    $repo = Get-GitRepositoryRoot -Path $Path
    if (-not $repo.Result.Available) {
        return '(Git is not installed. Research and planning can continue without Git; patch validation/application will require Git.)'
    }
    if (-not $repo.IsRepository) {
        return '(No Git repository detected for this project folder. This does not block read-only research or swarm planning. Before applying code patches, initialize a local Git repository or import the project through the GitHub option.)'
    }
    $branch = Invoke-GitCapture -Arguments @('-C',$Path,'branch','--show-current')
    $commit = Invoke-GitCapture -Arguments @('-C',$Path,'rev-parse','--short','HEAD')
    $status = Invoke-GitCapture -Arguments @('-C',$Path,'status','--short')
    if ($branch.ExitCode -ne 0 -or $commit.ExitCode -ne 0) {
        return '(Git repository detected, but branch/commit metadata could not be read. Do not assume the working tree is clean.)'
    }
    $statusText = if ($status.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($status.StdOut)) { $status.StdOut.Trim() } else { '(clean or status unavailable)' }
    return @"
Repository: $($repo.Root)
Branch: $($branch.StdOut.Trim())
HEAD: $($commit.StdOut.Trim())
Working tree status:
$statusText
"@
}

function Get-ProjectStateText {
    Ensure-Project
    if (-not $chkIncludeState.Checked) { return '(Shared project state omitted by user.)' }
    if (Test-Path -LiteralPath $script:StateFile) {
        return (Get-Content -LiteralPath $script:StateFile -Raw -Encoding UTF8)
    }
    return '(No shared state file.)'
}

function ConvertTo-ProjectRelativePaths {
    param([string[]]$Values,[string]$RootPath = '')
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($RootPath)) { $RootPath = $script:ProjectRoot }
    if (-not (Test-Path -LiteralPath $RootPath -PathType Container)) { throw "Source root does not exist: $RootPath" }
    $root = (Resolve-Path -LiteralPath $RootPath).Path.TrimEnd('\')
    $result = New-Object System.Collections.Generic.List[string]
    $seen = @{}
    foreach ($value in $Values) {
        if ([string]::IsNullOrWhiteSpace($value)) { continue }
        foreach ($raw in ([Regex]::Split([string]$value, '[;\r\n]+'))) {
            $relative = $raw.Trim() -replace '^[-*•]\s*',''
            $relative = $relative.Trim().Trim('"').Trim("'").Trim('`')
            if (-not $relative -or $relative -match '^(?i)\(none\)$') { continue }
            $relative = $relative.Replace('/', '\')
            if ($relative.StartsWith('.\')) { $relative = $relative.Substring(2) }
            if ([IO.Path]::IsPathRooted($relative)) { throw "Context path must be project-relative: $relative" }
            $full = [IO.Path]::GetFullPath((Join-Path $root $relative))
            if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
                $unescapedDot = [Regex]::Replace($relative, '\\(?=\.)', '')
                if ($unescapedDot -ne $relative) {
                    $candidateFull = [IO.Path]::GetFullPath((Join-Path $root $unescapedDot))
                    $prefix = $root.TrimEnd('\') + '\'
                    if ($candidateFull.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $candidateFull -PathType Leaf)) {
                        Add-Log "Normalized escaped filename path '$relative' to '$unescapedDot'."
                        $relative = $unescapedDot
                        $full = $candidateFull
                    }
                }
            }
            $prefix = $root.TrimEnd('\') + '\'
            if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Context path escapes the project folder: $relative" }
            if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
                throw "Context file does not exist in this agent's pinned snapshot: '$relative'. Check the exact project-relative path."
            }
            $normalized = $full.Substring($prefix.Length)
            if (-not $seen.ContainsKey($normalized.ToLowerInvariant())) {
                $seen[$normalized.ToLowerInvariant()] = $true
                $result.Add($normalized)
            }
        }
    }
    return @($result.ToArray())
}

function Get-ContextFilesText {
    param(
        [string[]]$Paths = $null,
        [string]$Role = 'current agent',
        [int]$MaxCharacters = 0,
        [string]$RootPath = ''
    )
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($RootPath)) { $RootPath = $script:ProjectRoot }
    if ($null -eq $Paths) {
        $Paths = @($txtContextFiles.Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    if ($MaxCharacters -le 0) {
        if ($Role -eq 'Lead') { $MaxCharacters = 85000 }
        else { $MaxCharacters = 20000 }
    }
    $safePaths = @(ConvertTo-ProjectRelativePaths -Values $Paths -RootPath $RootPath)
    if ($safePaths.Count -eq 0) { return '(No additional source files supplied.)' }

    # ChatGPT rejected worker prompts containing large embedded source bundles.
    # Use a conservative per-message budget and include only complete files.
    # Worker-specific files are passed first by Build-WorkerPrompt so that the
    # most relevant specialist material has priority over shared background.
    $builder = New-Object System.Text.StringBuilder
    $fileStats = New-Object System.Collections.Generic.List[string]
    $omitted = New-Object System.Collections.Generic.List[string]
    $total = 0
    $contentBudget = [Math]::Max(1000, $MaxCharacters - 1800)
    foreach ($relative in $safePaths) {
        $full = Join-Path $RootPath $relative
        $item = Get-Item -LiteralPath $full
        if ($item.Length -gt 1048576) {
            $omitted.Add(('{0} (file is {1:N0} bytes; over the 1 MiB safety limit)' -f $relative,$item.Length))
            continue
        }
        $content = Get-Content -LiteralPath $full -Raw -Encoding UTF8
        $chunk = "`r`n===== FILE: $relative =====`r`n$content`r`n===== END FILE =====`r`n"
        if (($total + $chunk.Length) -gt $contentBudget) {
            $omitted.Add(('{0} ({1:N0} chars; does not fit remaining context budget)' -f $relative,$chunk.Length))
            continue
        }
        $total += $chunk.Length
        $fileStats.Add(('{0} ({1:N0} chars)' -f $relative,$chunk.Length))
        [void]$builder.Append($chunk)
    }

    if ($omitted.Count -gt 0) {
        [void]$builder.Append("`r`n===== CONTEXT BUDGET NOTICE =====`r`n")
        [void]$builder.Append("The following Lead-selected files were NOT embedded in this message because of the per-message context budget. Their contents were NOT supplied; do not claim to have inspected them or infer their implementation. If one is essential, request the exact project-relative path using SWARM_NEED_FILES; the local harness can retrieve it from your dedicated pinned clone.`r`n")
        foreach ($entry in $omitted) { [void]$builder.Append('- ' + $entry + "`r`n") }
        [void]$builder.Append("===== END CONTEXT BUDGET NOTICE =====`r`n")
    }
    if ($builder.Length -eq 0) { return '(No selected source file contents fit the context budget. Request specific files or excerpts; do not infer their contents.)' }

    $breakdown = if ($fileStats.Count -gt 0) { $fileStats -join '; ' } else { '(none embedded)' }
    Add-Log ("Prepared context for {0}: {1:N0} characters from {2} file(s), budget {3:N0}; omitted {4} file(s). Included: {5}" -f $Role,$builder.Length,$fileStats.Count,$MaxCharacters,$omitted.Count,$breakdown)
    if ($omitted.Count -gt 0) { Add-Log ("Context omissions for {0}: {1}" -f $Role,($omitted -join '; ')) }
    return $builder.ToString()
}

function Get-ProjectFileInventory {
    param([string]$RootPath = '')
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($RootPath)) { $RootPath = $script:ProjectRoot }
    $RootPath = (Resolve-Path -LiteralPath $RootPath).Path.TrimEnd('\')
    $excluded = @('.git','bin','obj','node_modules','packages','.vs','.idea','TestResults','swarm-share')
    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push($RootPath)
    $paths = New-Object System.Collections.Generic.List[string]
    $maxFiles = 1800
    while ($stack.Count -gt 0 -and $paths.Count -lt $maxFiles) {
        $dir = $stack.Pop()
        foreach ($childDir in @(Get-ChildItem -LiteralPath $dir -Directory -Force -ErrorAction SilentlyContinue)) {
            if ($excluded -contains $childDir.Name) { continue }
            $stack.Push($childDir.FullName)
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $dir -File -Force -ErrorAction SilentlyContinue)) {
            $relative = $file.FullName.Substring($RootPath.TrimEnd('\').Length).TrimStart('\')
            if ($relative -match '(^|\\)\.git(\\|$)' -or $relative -match '(^|\\)(bin|obj|node_modules|packages|\.vs|\.idea|TestResults|swarm-share)(\\|$)') { continue }
            $paths.Add($relative)
            if ($paths.Count -ge $maxFiles) { break }
        }
    }
    $sorted = @($paths.ToArray() | Sort-Object)
    $text = $sorted -join "`r`n"
    if ($paths.Count -ge $maxFiles) { $text += "`r`n...(inventory truncated at $maxFiles files)..." }
    if ($text.Length -gt 60000) { $text = $text.Substring(0,60000) + "`r`n...(inventory text truncated)..." }
    return $text
}

function Get-ProjectFileSizeHints {
    param([string]$RootPath = '')
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($RootPath)) { $RootPath = $script:ProjectRoot }
    $RootPath = (Resolve-Path -LiteralPath $RootPath).Path.TrimEnd('\')
    $excluded = @('.git','bin','obj','node_modules','packages','.vs','.idea','TestResults','swarm-share')
    $interestingExtensions = @('.cs','.csproj','.sln','.md','.json','.hlsl','.glsl','.fx','.xml','.props','.targets','.toml','.yaml','.yml')
    $items = New-Object System.Collections.Generic.List[object]
    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push($RootPath)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        foreach ($childDir in @(Get-ChildItem -LiteralPath $dir -Directory -Force -ErrorAction SilentlyContinue)) {
            if ($excluded -contains $childDir.Name) { continue }
            $stack.Push($childDir.FullName)
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $dir -File -Force -ErrorAction SilentlyContinue)) {
            if ($interestingExtensions -notcontains $file.Extension.ToLowerInvariant()) { continue }
            $relative = $file.FullName.Substring($RootPath.TrimEnd('\').Length).TrimStart('\')
            $items.Add([pscustomobject]@{ Path=$relative; Bytes=[long]$file.Length })
        }
    }
    $largest = @($items | Sort-Object Bytes -Descending | Select-Object -First 35)
    if ($largest.Count -eq 0) { return '(No source/documentation size hints available.)' }
    return (($largest | ForEach-Object { '{0} | {1:N0} bytes' -f $_.Path,$_.Bytes }) -join "`r`n")
}

function Get-GitHubStarterContextPaths {
    param([string]$RootPath = '')
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($RootPath)) { $RootPath = $script:ProjectRoot }
    $names = @('README.md','README.txt','Directory.Build.props','Directory.Build.targets','Directory.Packages.props','global.json','NuGet.Config','package.json','pyproject.toml','Cargo.toml','go.mod')
    $files = @(Get-ChildItem -LiteralPath $RootPath -File -Force -ErrorAction SilentlyContinue | Where-Object { $names -contains $_.Name })
    $files += @(Get-ChildItem -LiteralPath $RootPath -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @('.sln','.csproj','.fsproj','.vbproj') })
    $dedup = @($files | Sort-Object -Property FullName -Unique | Select-Object -First 12)
    return @($dedup | ForEach-Object { $_.FullName.Substring($RootPath.TrimEnd('\').Length).TrimStart('\') })
}

function Import-GitHubProject {
    $urlText = $txtGitHubUrl.Text.Trim()
    if (-not $urlText) { throw 'Enter a GitHub repository or folder URL first.' }
    $uri = $null
    if (-not [Uri]::TryCreate($urlText, [UriKind]::Absolute, [ref]$uri)) { throw 'Enter a valid HTTPS GitHub URL.' }
    if ($uri.Scheme -ne 'https' -or $uri.Host -ine 'github.com' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
        throw 'For safety, use an HTTPS github.com repository or /tree/ folder URL. Do not embed credentials, query strings, or access tokens.'
    }

    # Accept either a repository URL or a GitHub folder URL:
    # https://github.com/OWNER/REPOSITORY
    # https://github.com/OWNER/REPOSITORY/tree/BRANCH/PATH/TO/SUBFOLDER
    $decodedPath = [Uri]::UnescapeDataString($uri.AbsolutePath).Trim('/')
    $segments = @($decodedPath -split '/')
    if ($segments.Count -lt 2) {
        throw 'GitHub URL must identify a repository: https://github.com/OWNER/REPOSITORY (or a /tree/BRANCH/SUBFOLDER URL).'
    }
    $owner = $segments[0]
    $repoSegment = $segments[1]
    if ($owner -notmatch '^[A-Za-z0-9_.-]+$' -or $repoSegment -notmatch '^(?<repo>[A-Za-z0-9_.-]+?)(?:\.git)?$') {
        throw 'GitHub URL has an invalid owner or repository name.'
    }
    $repo = $Matches.repo
    $urlBranch = ''
    $subfolder = ''
    if ($segments.Count -gt 2) {
        if ($segments[2] -ine 'tree' -or $segments.Count -lt 4) {
            throw 'Only repository URLs and GitHub folder URLs are supported. Folder URLs must use /tree/BRANCH/SUBFOLDER.'
        }
        $urlBranch = $segments[3]
        if ([string]::IsNullOrWhiteSpace($urlBranch)) { throw 'The GitHub folder URL is missing its branch name.' }
        if ($segments.Count -gt 4) {
            $subfolderSegments = @($segments[4..($segments.Count - 1)])
            foreach ($part in $subfolderSegments) {
                if ([string]::IsNullOrWhiteSpace($part) -or $part -eq '.' -or $part -eq '..' -or $part -match '[\\:]' -or $part -ieq '.git') {
                    throw "The GitHub subfolder path contains an unsupported segment: $part"
                }
            }
            $subfolder = $subfolderSegments -join '\'
        }
    }

    $branch = $txtGitHubBranch.Text.Trim()
    if ($branch -and $urlBranch -and $branch -ine $urlBranch) {
        throw "The Branch field ('$branch') conflicts with the branch in the URL ('$urlBranch'). Clear the Branch field or make them match."
    }
    if (-not $branch) { $branch = $urlBranch }
    if ($branch -and ($branch -notmatch '^[A-Za-z0-9._/-]+$' -or $branch.StartsWith('-') -or $branch.Contains('..') -or $branch.Contains('//'))) {
        throw 'Branch name contains unsupported characters. Use letters, numbers, dot, underscore, slash, and hyphen.'
    }
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { throw 'Git for Windows is required to import a GitHub repository. Install Git and ensure git.exe is on PATH.' }

    $url = "https://github.com/$owner/$repo.git"
    $importBase = Join-Path $env:LOCALAPPDATA 'LocalChatSwarm\GitHubImports'
    [void](New-Item -ItemType Directory -Path $importBase -Force)
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $folder = (Get-SafeName ($owner + '_' + $repo)) + '_' + $stamp
    $destination = Join-Path $importBase $folder
    if (Test-Path -LiteralPath $destination) { throw "Import destination already exists: $destination" }

    Add-Log "Cloning GitHub repository locally: $url"
    Add-Log "Git authentication remains local. Private repositories use the user's configured Git Credential Manager; no credentials are copied into prompts."
    $cloneArgs = @('clone','--depth','1','--single-branch')
    if ($branch) { $cloneArgs += @('--branch',$branch) }
    $cloneArgs += @($url,$destination)
    $cloneResult = Invoke-GitCapture -Arguments $cloneArgs
    $cloneExit = $cloneResult.ExitCode
    $rtbGitOutput.Text = $cloneResult.Output.Trim()
    if (-not $cloneResult.Available -or $cloneExit -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $destination '.git') -PathType Container)) {
        if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue }
        throw "GitHub clone failed (exit $cloneExit). Check the repository URL, branch, network connection, and local Git Credential Manager sign-in. No AI agent received GitHub access.`r`n$($rtbGitOutput.Text)"
    }

    # A /tree/ URL narrows the active project root to that subfolder. The full
    # repository remains cloned locally so Git history and patch application work.
    $projectDestination = $destination
    if ($subfolder) {
        $projectDestination = Join-Path $destination $subfolder
        if (-not (Test-Path -LiteralPath $projectDestination -PathType Container)) {
            Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue
            throw "The selected subfolder does not exist on branch '$branch': $subfolder"
        }
    }

    Initialize-Project -Path $projectDestination -SourceType GitHub -RepositoryUrl $url -Branch $branch
    $starter = @(Get-GitHubStarterContextPaths)
    $txtContextFiles.Text = $starter -join "`r`n"
    Add-Log "GitHub snapshot imported locally to $destination."
    if ($subfolder) {
        Add-Log "Active project root limited to repository subfolder: $subfolder"
    }
    Add-Log 'The source will not be pulled or pushed by this swarm session.'
    $starterSummary = '(none found; Lead will use file inventory)'
    if ($starter.Count -gt 0) { $starterSummary = $starter -join ', ' }
    Add-Log ("Starter context selected for Lead: {0}" -f $starterSummary)

    $branchSummary = '(default branch)'
    if (-not [string]::IsNullOrWhiteSpace($branch)) { $branchSummary = $branch }
    $gitOutputLines = @(
        "Imported from: $url"
        "Branch: $branchSummary"
        "Repository snapshot: $destination"
        "Active project root: $projectDestination"
        "Selected subfolder: $(if ($subfolder) { $subfolder } else { '(repository root)' })"
        ''
        $rtbGitOutput.Text
    )
    $rtbGitOutput.Text = $gitOutputLines -join "`r`n"
    Refresh-GitStatus
    Show-InfoMessage "GitHub repository cloned locally.`r`n`r`nActive project: $projectDestination`r`n`r`nOnly files under the active project root are inventoried, offered as context, patch-validated, and exported. GitHub credentials stay with local Git. The final ZIP excludes .git metadata."
}

function Export-ProjectZip {
    Ensure-Project
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $projectName = Split-Path -Path $script:ProjectRoot -Leaf
    if (-not $projectName) { $projectName = 'Project' }
    $downloads = Join-Path $env:USERPROFILE 'Downloads'
    if (-not (Test-Path -LiteralPath $downloads -PathType Container)) { $downloads = [Environment]::GetFolderPath('MyDocuments') }
    $dialog = New-Object System.Windows.Forms.SaveFileDialog
    $dialog.Title = 'Export project snapshot as ZIP'
    $dialog.Filter = 'ZIP archive (*.zip)|*.zip'
    $dialog.InitialDirectory = $downloads
    $dialog.FileName = ($projectName + '_LocalChatSwarm_' + (Get-Date -Format 'yyyyMMdd_HHmm') + '.zip')
    $dialog.OverwritePrompt = $true
    if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return }
    $destination = [IO.Path]::GetFullPath($dialog.FileName)
    $rootPrefix = $script:ProjectRoot.TrimEnd('\') + '\'
    if ($destination.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose an export location outside the project folder so the ZIP cannot include itself.'
    }
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Force }

    $archive = [System.IO.Compression.ZipFile]::Open($destination,[System.IO.Compression.ZipArchiveMode]::Create)
    $added = 0
    $skipped = 0
    try {
        foreach ($file in Get-ChildItem -LiteralPath $script:ProjectRoot -Recurse -File -Force -ErrorAction SilentlyContinue) {
            $relative = $file.FullName.Substring($script:ProjectRoot.TrimEnd('\').Length).TrimStart('\')
            $segments = @($relative -split '\\')
            if ($segments -contains '.git' -or $segments -contains 'swarm-share') { $skipped++; continue }
            if ($file.FullName -ieq $destination) { continue }
            $entryName = $relative.Replace('\','/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$entryName,[System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
            $added++
        }
    }
    finally { $archive.Dispose() }
    $sizeMb = [Math]::Round((Get-Item -LiteralPath $destination).Length / 1MB,2)
    $zipSummaryLines = @(
        'ZIP export created:'
        $destination
        ''
        "Files included: $added"
        "Git / swarm metadata files skipped: $skipped"
        "Archive size: $sizeMb MB"
    )
    $rtbGitOutput.Text = $zipSummaryLines -join "`r`n"
    Add-Log "Exported project ZIP: $destination ($added files, $sizeMb MB; .git and swarm-share excluded)."
    Show-InfoMessage "Project ZIP export complete.`r`n`r`nFiles included: $added`r`nArchive size: $sizeMb MB`r`n`r`n$destination"
}

function Get-RoleName {
    if ($null -eq $cmbRole.SelectedItem) { return 'Lead' }
    return [string]$cmbRole.SelectedItem
}

function Get-WorkerLimit {
    return [int]$numWorkers.Value
}

function Get-WorkerCount {
    if ($script:PlannedWorkerCount -gt 0) { return [int]$script:PlannedWorkerCount }
    return Get-WorkerLimit
}

function Get-RegisteredWindowSummary {
    $parts = @()
    foreach ($key in $script:RegisteredWindows.Keys) {
        $w = $script:RegisteredWindows[$key]
        $parts += "$key = $($w.ProcessName) / $($w.Title) / HWND 0x$('{0:X}' -f $w.Handle.ToInt64())"
    }
    if ($parts.Count -eq 0) { return '(No browser windows registered yet.)' }
    return ($parts -join "`r`n")
}

function Build-LeadPrompt {
    Ensure-Project
    $task = $txtTask.Text.Trim()
    if (-not $task) { throw 'Enter the overall task before building the Lead prompt.' }
    $workerLimit = Get-WorkerLimit
    $leadWorkspace = Ensure-AgentWorkspace -Role 'Lead'
    $leadProjectRoot = [string]$leadWorkspace.ProjectRoot
    $context = Get-ContextFilesText -RootPath $leadProjectRoot -Role 'Lead'
    # Track exactly which starter-context files were embedded in the Lead's
    # initial prompt. Merge Manager can then distinguish actual Lead evidence
    # from filenames that merely appeared in the project inventory.
    if (-not $script:WorkerSourcePaths) { $script:WorkerSourcePaths = @{} }
    if (-not $script:WorkerSourceContexts) { $script:WorkerSourceContexts = @{} }
    $leadEmbeddedMatches = [Regex]::Matches($context, '(?m)^===== FILE: (.*?) =====$')
    $script:WorkerSourcePaths['Lead'] = @($leadEmbeddedMatches | ForEach-Object { $_.Groups[1].Value.Trim() })
    $script:WorkerSourceContexts['Lead'] = [string]$context
    $inventory = Get-ProjectFileInventory -RootPath $leadProjectRoot
    $fileSizeHints = Get-ProjectFileSizeHints -RootPath $leadProjectRoot
    $state = Get-ProjectStateText
    $gitBaseline = Get-GitBaselineText -Path $leadProjectRoot
    $leadThink = if ($chkLeadThink.Checked) { 'ON' } else { 'OFF' }
    $workspaceDescription = Get-AgentWorkspaceDescription -Role 'Lead'
    $repositoryReference = if ($script:ProjectSourceType -eq 'GitHub') {
        "GitHub reference: $($script:GitHubRepositoryUrl) | branch: $($script:GitHubBranch) | imported commit: $($leadWorkspace.Commit). The harness created a dedicated pinned local clone for the Lead. Request exact source files through SWARM_NEED_FILES; the harness reads them from this Lead clone. Do not use the live remote or a newer revision."
    } else { 'Local folder source; no remote repository reference.' }
    if ($chkLeadControlsContext.Checked) {
        $leadContextDelegation = 'ENABLED: you choose shared and per-worker context files plus worker-specific instructions.'
    }
    else {
        $leadContextDelegation = "DISABLED: use the user's manually selected shared context files and global worker instruction; set all Lead-selected context/instruction fields to (none)."
    }
    $script:CurrentPrompt = @"
You are the LEAD / PROJECT COORDINATOR in a supervised multi-chat coding swarm.

PROJECT ROOT (canonical integration project): $script:ProjectRoot
AGENT'S DEDICATED SOURCE WORKSPACE:`r`n$workspaceDescription`r`nPROJECT SOURCE REFERENCE: $repositoryReference
MAXIMUM WORKER CAPACITY: $workerLimit (you choose the actual number)
LEAD INITIAL THINK SETTING: $leadThink (already selected by the harness for this first message)

USER'S PLAIN-LANGUAGE GOAL (this may be brief or informal):
$task

HIDDEN TASK-INTERPRETATION RESPONSIBILITY:
The user intentionally provides only the desired outcome, not a technical plan, agent prompt, file list, implementation contract, or response schema. You must derive those details from the supplied project context and inventory. Do not ask the user to write technical instructions or machine-readable formatting.
- Translate the plain-language goal into a focused engineering objective, concrete work areas, and verifiable acceptance criteria.
- Infer the relevant project subsystems and specialist roles from the actual repository context.
- For broad requests such as an optimization pass, first identify real hot paths and measurable bottlenecks; do not invent optimizations or trade away quality without permission.
- For visual-fidelity requests, focus on the actual rendering, materials, geometry, lighting, shaders, and asset paths relevant to the requested appearance.
- For bug reports, trace the reported symptom through the actual implementation and distinguish confirmed causes from hypotheses.
- Avoid unrelated cleanup, broad refactoring, or expanding the task beyond the user's stated outcome.
- If details are missing, prefer a discovery-first assignment and state assumptions rather than blocking on questions that source inspection can resolve.
- Before the machine-readable plan, provide a short human-readable interpretation of the goal, proposed approach, and any important assumptions.
All orchestration details below are harness requirements; the user does not need to supply or understand them.

CURRENT SHARED PROJECT STATE:
$state

LOCAL GIT BASELINE (status only; source is not uploaded automatically):
$gitBaseline

SOURCE CONTEXT READ FROM THE LEAD'S DEDICATED PINNED CLONE BY THE LOCAL HARNESS:
$context

PROJECT FILE INVENTORY FROM THE LEAD'S DEDICATED CLONE (exact active-project-relative paths; names do not imply file contents are supplied):
$inventory

LARGER SOURCE FILE SIZE HINTS (path | bytes; use this to avoid choosing huge files unnecessarily):
$fileSizeHints

LEAD CONTROL OF WORKER CONTEXT / INSTRUCTIONS: $leadContextDelegation

YOUR JOB:
1. Understand the task and supplied project context. Do not implement code yourself.
2. Decide how many workers are genuinely useful, from 1 through $workerLimit. Use fewer when work is sequential or tightly coupled; do not fill every slot just because it is available.
3. Give each worker a distinct specialist role suited to the task (for example Researcher, API Investigator, Implementer, Performance Engineer, Test Engineer, or Independent Reviewer). Worker labels remain Worker 1, Worker 2, etc., but include the specialist role in the assignment block.
4. Give each worker one independent assignment with minimal overlapping files. Prefer parallel work only where dependencies allow it; keep tightly coupled work sequential.
5. Decide separately whether each worker should use ChatGPT's Think option for its first message. Use THINK ON only for complex reasoning, tricky API/lifecycle work, architecture decisions, concurrency, or difficult debugging. Prefer OFF for bounded research or straightforward implementation.
6. Decide whether the Merge Manager should use Think. Consider integration conflicts, cross-file changes, architectural risk, and patch complexity. Use OFF when a simple review is sufficient.
7. Recommend a Think setting for any follow-up message to you as Lead, if one is likely to be needed. Your initial Think setting has already been selected by the user and cannot be retroactively changed.
8. Identify exact files each worker should inspect or modify. Do not assume access to files not included in the prompt.
9. Establish interfaces/contracts between workers before they implement overlapping systems.
10. Include constraints, expected deliverables, and verification steps in each assignment.
11. Explicitly identify dependencies and sequencing. Do not invent files or APIs. Clearly label what still requires repository inspection.
12. Do not ask workers to push to GitHub, access credentials, or commit changes.
13. When Lead context delegation is ENABLED, choose a small, relevant set of existing project-relative files to embed as shared context for all workers, and add any additional worker-specific context files in each assignment. Choose paths only from the supplied project inventory or source context. Keep each worker prompt below 200,000 characters of file contents (the harness hard limit is 240,000 characters per worker). Shared context is repeated for every worker, so choose only a few high-value shared files and add only necessary specialist-specific files. Avoid large generated or data files.
14. When Lead context delegation is ENABLED, write useful, concrete worker-specific instructions in each assignment. When disabled, set the two new fields to (none).
15. For any assignment that creates a NEW text file, tell the worker to return the complete file in the harness SWARM_FILE artifact format, not a hand-written unified diff. The worker prompt reinforces this override. All paths must be relative to the ACTIVE PROJECT ROOT, not the Git repository root or a repeated FPSBooster folder prefix.

IMPORTANT USAGE GUIDANCE:
- Each worker will receive one initial message in a fresh Temporary Chat. The harness will apply the Think preference you specify immediately before sending that message.
- The Merge Manager chat will be opened now but receives its merge prompt later. Its Think preference will be applied when that prompt is sent.
- Think is a per-message option on this account, not a permanent conversation-wide setting.
- The harness will create exactly the number of worker chats you specify and one Merge Manager chat.

DYNAMIC LOCAL-SOURCE REQUEST PROTOCOL (LEAD AND WORKERS):
The file inventory lists paths but does not provide their contents. Do not assume that a listed file has been supplied. If exact source is necessary before planning, request it using the block below. IMPORTANT: for a GitHub-imported project, the harness has created a dedicated local clone for this Lead at the exact imported commit. The harness will create a separate clone for each worker and Merge Manager from the same local snapshot. Request exact paths using SWARM_NEED_FILES; the harness reads those files from your own clone. Do not browse, fetch, or rely on a newer GitHub revision. When the harness reports that files were not embedded, decide whether they are truly essential before requesting them. The user may choose to provide the files from the local snapshot OR proceed with the available inventory/context and delegate deeper inspection to workers. Do not make a file request merely because a file is relevant; request it only when its contents are essential to choose a safe plan.
Use this exact format, with no Markdown fence around the markers:
@@@SWARM_NEED_FILES_BEGIN@@@
REASON: Briefly explain what cannot be verified without these files.
PATH: CullingService.cs
PATH: TextureStreamingService.cs | LINES: 1-220
@@@SWARM_NEED_FILES_END@@@
Use one PATH line per file; optional LINES ranges are inclusive and limited to 500 lines. Request the smallest useful set, no more than 8 files per round. After the harness sends the requested source addendum, continue in the same conversation and then produce the normal Lead plan or worker deliverable. You may request up to three rounds if essential. Do not ask the user to upload files or tell agents to clone/fetch the repository.

LEAD-SPECIFIC RULE: If a key source file is needed to choose the right specialists, divide the work safely, or identify the relevant subsystem, request it BEFORE producing the structured plan. A Lead response containing SWARM_NEED_FILES is an intermediate context request, not a failed plan. After the harness supplies it, produce the complete machine-readable plan and assignments.

WORKER-SPECIFIC RULE: If essential source is missing, return SWARM_NEED_FILES rather than NO PATCH. A response may contain findings plus a request block; do not provide a final artifact until the missing source has been supplied and assessed.

REQUIRED MACHINE-READABLE PLAN:
Return exactly one plan block with these fields. Use ON or OFF only. Do not omit any field.
@@@SWARM_PLAN_BEGIN@@@
WORKER_COUNT: 2
WORKER_1_THINK: ON
WORKER_2_THINK: OFF
MERGE_THINK: ON
LEAD_FOLLOWUP_THINK: OFF
@@@SWARM_PLAN_END@@@
Replace the example values with your actual decisions. Include one WORKER_n_THINK line for every worker from 1 through WORKER_COUNT, and no lines for unused workers.

REQUIRED SHARED WORKER CONTEXT BLOCK:
Return exactly one block after the plan. When Lead context delegation is ENABLED, list project-relative files whose full contents should be embedded in every worker prompt, one path per line. When disabled, return (none).
@@@SHARED_CONTEXT_BEGIN@@@
README.md
src/RelevantSharedContract.cs
@@@SHARED_CONTEXT_END@@@

REQUIRED ASSIGNMENT BLOCKS:
After the plan block, create one block per worker, using exactly this format. Do not wrap blocks in Markdown code fences:
@@@ASSIGNMENT: Worker 1@@@
Agent role: Specialist role name
Objective: Concise objective
Scope: Scope details
Files to inspect: project-relative paths
Files permitted to modify: project-relative paths or (none)
Context files to embed: src/WorkerSpecificContext.cs; docs/RelevantGuide.md
Worker-specific instructions: Role-specific guidance (may continue on following lines; use (none) if unnecessary).
Constraints: Constraints
Deliverables: Deliverables
Validation: Validation steps
@@@ASSIGNMENT_END@@@

Repeat for each assigned worker using the exact worker name. The number and names of assignment blocks must exactly match WORKER_COUNT. Context file paths must be existing project-relative paths from the supplied inventory. Keep the context selection focused. Do not implement code yourself. Do not ask workers to modify the same files unless you define a clear contract and sequence.
For reliable parsing, put the Agent role value on the same line as `Agent role:` and put the Context files to embed list on the same line as its label, separated by semicolons. Other field values may continue on following lines. Copy every project path exactly as shown in the inventory: do not escape periods, insert backslashes before file extensions, add Markdown links, or wrap paths in code formatting. Do not add literal backslash characters to the ends of lines. Do not wrap the machine-readable blocks in Markdown code fences.
"@
    Set-PromptPreview
    Add-Log "Built Lead planning prompt with worker cap $workerLimit and initial Think $leadThink."
}

function Get-LeadAssignmentFieldValue {
    param(
        [Parameter(Mandatory=$true)][string]$Assignment,
        [Parameter(Mandatory=$true)][string]$Field
    )
    $fieldNames = @('Agent role','Objective','Scope','Files to inspect','Files permitted to modify','Context files to embed','Worker-specific instructions','Constraints','Deliverables','Validation')
    $nextFieldPattern = (($fieldNames | ForEach-Object { [Regex]::Escape($_) }) -join '|')
    $pattern = '(?ims)^[ \t]*' + [Regex]::Escape($Field) + '[ \t]*:[ \t]*(.*?)(?=^[ \t]*(?:' + $nextFieldPattern + ')[ \t]*:|\z)'
    $match = [Regex]::Match($Assignment, $pattern)
    if (-not $match.Success) { return $null }
    return $match.Groups[1].Value.Trim()
}

function Parse-LeadSwarmPlan {
    param([Parameter(Mandatory=$true)][string]$Text)

    # Some copied responses contain a literal backslash at the end of each line
    # (Markdown hard-break formatting). The machine-readable protocol uses real
    # line breaks, so normalize those optional trailing slashes before parsing.
    $Text = [Regex]::Replace($Text, '(?m)\\+[ \t]*\r?$', '')

    $planBeginCount = [Regex]::Matches($Text, '@@@SWARM_PLAN_BEGIN@@@').Count
    $planEndCount = [Regex]::Matches($Text, '@@@SWARM_PLAN_END@@@').Count
    if ($planBeginCount -ne 1 -or $planEndCount -ne 1) {
        throw 'Lead response must contain exactly one complete @@@SWARM_PLAN_BEGIN@@@ / @@@SWARM_PLAN_END@@@ block.'
    }
    $planMatch = [Regex]::Match($Text, '(?s)@@@SWARM_PLAN_BEGIN@@@\s*(.*?)\s*@@@SWARM_PLAN_END@@@')
    if (-not $planMatch.Success) { throw 'Lead response has an incomplete structured swarm plan.' }
    $body = $planMatch.Groups[1].Value

    $sharedContextBegin = [Regex]::Matches($Text, '@@@SHARED_CONTEXT_BEGIN@@@').Count
    $sharedContextEnd = [Regex]::Matches($Text, '@@@SHARED_CONTEXT_END@@@').Count
    if ($sharedContextBegin -ne 1 -or $sharedContextEnd -ne 1) {
        throw 'Lead response must contain exactly one complete @@@SHARED_CONTEXT_BEGIN@@@ / @@@SHARED_CONTEXT_END@@@ block.'
    }
    $sharedContextMatch = [Regex]::Match($Text, '(?s)@@@SHARED_CONTEXT_BEGIN@@@\s*(.*?)\s*@@@SHARED_CONTEXT_END@@@')
    if (-not $sharedContextMatch.Success) { throw 'Lead response has an incomplete shared context block.' }
    $leadSelectedSharedPaths = @(ConvertTo-ProjectRelativePaths -Values @($sharedContextMatch.Groups[1].Value))

    $countMatches = [Regex]::Matches($body, '(?im)^\s*WORKER_COUNT\s*:\s*(\d+)\s*$')
    if ($countMatches.Count -ne 1) { throw 'Lead plan must contain exactly one WORKER_COUNT field.' }
    $count = [int]$countMatches[0].Groups[1].Value
    $limit = Get-WorkerLimit
    if ($count -lt 1 -or $count -gt $limit) {
        throw "Lead chose $count worker(s), but the allowed range is 1 through $limit. Increase the worker cap or ask the Lead for a smaller team."
    }

    $thinkModes = @{}
    $leadFollowupMatches = [Regex]::Matches($body, '(?im)^\s*LEAD_FOLLOWUP_THINK\s*:\s*(ON|OFF)\s*$')
    $mergeModeMatches = [Regex]::Matches($body, '(?im)^\s*MERGE_THINK\s*:\s*(ON|OFF)\s*$')
    if ($leadFollowupMatches.Count -ne 1) { throw 'Lead plan must contain exactly one LEAD_FOLLOWUP_THINK: ON or OFF field.' }
    if ($mergeModeMatches.Count -ne 1) { throw 'Lead plan must contain exactly one MERGE_THINK: ON or OFF field.' }

    $thinkModes['Lead Initial'] = [bool]$chkLeadThink.Checked
    $thinkModes['Lead'] = ($leadFollowupMatches[0].Groups[1].Value.ToUpperInvariant() -eq 'ON')
    $thinkModes['Merge Manager'] = ($mergeModeMatches[0].Groups[1].Value.ToUpperInvariant() -eq 'ON')

    $assignments = @{}
    $specializations = @{}
    $workerContextFiles = @{}
    $workerInspectFiles = @{}
    $workerInstructions = @{}
    $workerPermittedPaths = @{}
    for ($i = 1; $i -le $count; $i++) {
        $role = "Worker $i"
        $modePattern = '(?im)^\s*WORKER_{0}_THINK\s*:\s*(ON|OFF)\s*$' -f $i
        $modeMatches = [Regex]::Matches($body, $modePattern)
        if ($modeMatches.Count -ne 1) { throw "Lead plan must contain exactly one WORKER_${i}_THINK: ON or OFF field." }
        $thinkModes[$role] = ($modeMatches[0].Groups[1].Value.ToUpperInvariant() -eq 'ON')

        $assignmentMatches = [Regex]::Matches($Text, '(?is)@@@ASSIGNMENT:\s*' + [Regex]::Escape($role) + '\s*@@@(.*?)@@@ASSIGNMENT_END@@@')
        if ($assignmentMatches.Count -ne 1) { throw "Lead response must contain exactly one assignment block for $role." }
        $assignment = $assignmentMatches[0].Groups[1].Value.Trim()
        if ([string]::IsNullOrWhiteSpace($assignment)) { throw "$role assignment block is empty." }
        $requiredFields = @('Agent role','Objective','Scope','Files to inspect','Files permitted to modify','Context files to embed','Worker-specific instructions','Constraints','Deliverables','Validation')
        $fieldValues = @{}
        foreach ($field in $requiredFields) {
            $fieldValue = Get-LeadAssignmentFieldValue -Assignment $assignment -Field $field
            if ($null -eq $fieldValue) {
                throw "$role assignment is missing the '${field}:' field. Re-ask the Lead for a complete assignment block."
            }
            $fieldValues[$field] = $fieldValue
        }
        $roleLines = @($fieldValues['Agent role'] -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        if ($roleLines.Count -eq 0) { throw "$role must specify a non-empty Agent role." }
        $specializations[$role] = $roleLines[0]
        $workerInspectFiles[$role] = @(ConvertTo-ProjectRelativePaths -Values @($fieldValues['Files to inspect']))
        if ($chkLeadControlsContext.Checked) {
            $workerContextFiles[$role] = @(ConvertTo-ProjectRelativePaths -Values @($fieldValues['Context files to embed']))
        }
        else { $workerContextFiles[$role] = @() }
        $workerInstructions[$role] = if ($chkLeadControlsContext.Checked) { $fieldValues['Worker-specific instructions'].Trim() } else { '' }
        $permittedValue = [string]$fieldValues['Files permitted to modify']
        $permittedMatches = [Regex]::Matches($permittedValue, '(?i)(?:[A-Za-z0-9_.-]+[\\/])*[A-Za-z0-9_.-]+\.[A-Za-z0-9]+')
        $permittedList = New-Object System.Collections.Generic.List[string]
        foreach ($permittedMatch in $permittedMatches) {
            $permittedPath = $permittedMatch.Value.Replace('\.','.').Replace('\','/').Trim()
            while ($permittedPath.StartsWith('./')) { $permittedPath = $permittedPath.Substring(2) }
            $projectLeaf = Split-Path -Path $script:ProjectRoot -Leaf
            if ($permittedPath.StartsWith($projectLeaf + '/',[StringComparison]::OrdinalIgnoreCase)) { $permittedPath = $permittedPath.Substring($projectLeaf.Length + 1) }
            if (-not [string]::IsNullOrWhiteSpace($permittedPath) -and -not ($permittedList -contains $permittedPath)) { $permittedList.Add($permittedPath) }
        }
        $workerPermittedPaths[$role] = @($permittedList.ToArray())
        $assignments[$role] = $assignment
    }

    $allWorkerThinkFields = [Regex]::Matches($body, '(?im)^\s*WORKER_\d+_THINK\s*:\s*(ON|OFF)\s*$')
    if ($allWorkerThinkFields.Count -ne $count) {
        throw "Lead plan specifies $count worker(s), but contains $($allWorkerThinkFields.Count) worker Think setting(s). Remove settings for unused workers."
    }

    $allAssignmentMarkers = [Regex]::Matches($Text, '(?im)^\s*@@@ASSIGNMENT:\s*Worker\s+\d+\s*@@@\s*$')
    if ($allAssignmentMarkers.Count -ne $count) {
        throw "Lead plan specifies $count worker(s), but the response contains $($allAssignmentMarkers.Count) numbered assignment block(s)."
    }

    return [pscustomobject]@{
        WorkerCount = $count
        ThinkModes = $thinkModes
        Assignments = $assignments
        Specializations = $specializations
        SharedContextFiles = if ($chkLeadControlsContext.Checked) { $leadSelectedSharedPaths } else { @(ConvertTo-ProjectRelativePaths -Values @($txtContextFiles.Text)) }
        WorkerContextFiles = $workerContextFiles
        WorkerInspectFiles = $workerInspectFiles
        WorkerInstructions = $workerInstructions
        WorkerPermittedPaths = $workerPermittedPaths
        ImportedAt = Get-Date
    }
}

function Extract-Assignment {
    param([string]$Text,[string]$Worker)
    $escaped = [Regex]::Escape($Worker)
    $pattern = "(?s)@@@ASSIGNMENT:\s*$escaped\s*@@@(.*?)@@@ASSIGNMENT_END@@@"
    $match = [Regex]::Match($Text, $pattern, [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($match.Success) { return $match.Groups[1].Value.Trim() }
    return ''
}

function Build-WorkerPrompt {
    Ensure-Project
    $role = Get-RoleName
    if ($role -notmatch '^Worker [0-9]+$') { throw 'Select a Worker role before building a worker prompt.' }
    $workerIndex = [int]($role -replace '^Worker ', '')
    if ($workerIndex -lt 1 -or $workerIndex -gt (Get-WorkerCount)) { throw "$role is outside the current configured worker count ($(Get-WorkerCount)). Run Auto-setup or increase Worker count first." }
    if (-not $script:LastLeadResponse) { throw 'Import the Lead response first.' }
    $assignment = Extract-Assignment -Text $script:LastLeadResponse -Worker $role
    if (-not $assignment) { throw "No assignment block for $role was found in the imported Lead response." }
    $agentWorkspace = Ensure-AgentWorkspace -Role $role
    $agentProjectRoot = [string]$agentWorkspace.ProjectRoot
    $agentWorkspaceDescription = Get-AgentWorkspaceDescription -Role $role
    $specialization = 'Assigned specialist'
    if ($script:LatestLeadPlan -and $script:LatestLeadPlan.Specializations.ContainsKey($role)) {
        $specialization = [string]$script:LatestLeadPlan.Specializations[$role]
    }
    $leadExtra = ''
    $inspectionPaths = @()
    if ($script:LatestLeadPlan -and $script:LatestLeadPlan.WorkerInspectFiles.ContainsKey($role)) {
        $inspectionPaths = @($script:LatestLeadPlan.WorkerInspectFiles[$role])
    }
    if ($script:LatestLeadPlan -and $chkLeadControlsContext.Checked) {
        # Files to inspect are the primary source targets; then add specialist
        # context and shared background. The context builder embeds only complete
        # files within budget and reports omissions. Missing files can be requested
        # later through SWARM_NEED_FILES from this local imported snapshot.
        $contextPaths = @()
        $contextPaths += $inspectionPaths
        if ($script:LatestLeadPlan.WorkerContextFiles.ContainsKey($role)) {
            $contextPaths += @($script:LatestLeadPlan.WorkerContextFiles[$role])
        }
        $contextPaths += @($script:LatestLeadPlan.SharedContextFiles)
        if ($script:LatestLeadPlan.WorkerInstructions.ContainsKey($role)) {
            $leadExtra = [string]$script:LatestLeadPlan.WorkerInstructions[$role]
        }
    }
    else {
        $contextPaths = @($txtContextFiles.Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    $context = Get-ContextFilesText -Paths $contextPaths -Role $role -MaxCharacters 20000 -RootPath $agentProjectRoot
    # Record only files whose full contents were actually embedded, not merely
    # files named as desired inspection targets. Merge Manager uses this exact list.
    if (-not $script:WorkerSourceContexts) { $script:WorkerSourceContexts = @{} }
    if (-not $script:WorkerSourcePaths) { $script:WorkerSourcePaths = @{} }
    $script:WorkerSourceContexts[$role] = [string]$context
    $embeddedMatches = [Regex]::Matches($context, '(?m)^===== FILE: (.*?) =====$')
    $embeddedPaths = @($embeddedMatches | ForEach-Object { $_.Groups[1].Value.Trim() })
    $script:WorkerSourcePaths[$role] = $embeddedPaths
    if ($script:ProjectSourceType -eq 'GitHub') {
        $projectSourceDescription = "GitHub provenance: $($script:GitHubRepositoryUrl), branch $($script:GitHubBranch), pinned commit $($agentWorkspace.Commit). You have a dedicated one-time local clone managed by the harness. Request any needed exact source files with SWARM_NEED_FILES; the harness retrieves them from YOUR own clone. Do not use the live remote or a newer revision."
    }
    else {
        $projectSourceDescription = 'User-selected local folder; supplied file contents and local project root are authoritative.'
    }
    $state = Get-ProjectStateText
    $gitBaseline = Get-GitBaselineText -Path $agentProjectRoot
    $manualExtra = $txtWorkerInstruction.Text.Trim()
    $extraParts = @()
    if (-not [string]::IsNullOrWhiteSpace($manualExtra)) { $extraParts += $manualExtra }
    if (-not [string]::IsNullOrWhiteSpace($leadExtra)) { $extraParts += $leadExtra }
    $extra = $extraParts -join "`r`n`r`n"
    if ([string]::IsNullOrWhiteSpace($extra)) { $extraDisplay = '(None.)' } else { $extraDisplay = $extra }
    $script:CurrentPrompt = @"
You are $role, acting as $specialization, in a supervised multi-chat coding swarm.

CANONICAL INTEGRATION PROJECT ROOT: $script:ProjectRoot`r`nYOUR DEDICATED SOURCE WORKSPACE:`r`n$agentWorkspaceDescription`r`nPROJECT SOURCE: $projectSourceDescription
OVERALL TASK: $($txtTask.Text.Trim())

YOUR ASSIGNMENT:
$assignment

HARNESS OUTPUT-FORMAT OVERRIDE:
The local harness requires complete SWARM_FILE artifact blocks for every newly created text file, even if the Lead assignment mentions a unified diff. This is intentional: the harness generates canonical unified diff syntax locally so AI-generated hunk counts and +/- prefixes cannot corrupt new-file patches. Existing-file edits still use unified diffs.

CURRENT SHARED PROJECT STATE:
$state

LOCAL GIT BASELINE:
$gitBaseline

SOURCE CONTEXT PROVIDED BY THE HARNESS FROM YOUR DEDICATED PINNED CLONE:
$context

FILES TO INSPECT FROM THE LEAD ASSIGNMENT (these are targets, not proof that the contents were embedded):
$($inspectionPaths -join "`r`n")

ACTUALLY EMBEDDED SOURCE FILES:
$($embeddedPaths -join "`r`n")

ADDITIONAL INSTRUCTION:
$extraDisplay

RULES:
- You have a dedicated one-time local clone pinned to the same commit as every other agent. The harness reads files from this clone when you request exact paths; you cannot execute commands against the Windows path directly from ChatGPT.
- Work only within your assigned scope. Do not edit files directly; you are returning a proposed patch for the Merge Manager.
- Use only supplied source context and facts you can actually verify. Do not invent APIs, file contents, test results, or build results.
- If more source files are required, do not stop with NO PATCH and do not ask the user to upload files. Request exact files from YOUR dedicated pinned clone using the SWARM_NEED_FILES block below. The harness services the request from this agent's clone; no separate upload or remote GitHub access is needed.
- Only claim to have inspected files listed under ACTUALLY EMBEDDED SOURCE FILES or later supplied in a harness context addendum. A path in Files to inspect is only an inspection target until its contents are supplied.
- Coordinate contracts with the Lead's plan; do not independently change shared interfaces.
- Prefer minimal, performance-conscious changes and preserve existing behavior.
- Do not push, commit, access GitHub credentials, or request direct repository access.

REQUIRED RESPONSE:
1. Brief findings and implementation summary.
2. Machine-readable change material: complete SWARM_FILE artifact blocks for new text files and/or a unified Git diff for modifications to existing files. Do not include files outside your assignment.
3. Tests actually performed, or explicitly state NOT RUN.
4. Risks, assumptions, and files you still need.

RESPONSE FORMAT RULES (IMPORTANT):
- All file paths must be relative to the ACTIVE PROJECT ROOT shown above. If the active project root is FPSBooster, use `SWARM_TEST_ARCHITECTURE.md`, NOT `FPSBooster/SWARM_TEST_ARCHITECTURE.md`.
- For every NEW text file (especially new Markdown reports), return the COMPLETE file contents using one artifact block per file. Do NOT hand-write a unified diff for a new file; the local harness will generate a canonical Git patch from the complete content.
- Use this exact artifact format, without a Markdown code fence around the outer markers:
@@@SWARM_FILE_BEGIN@@@
PATH: SWARM_TEST_REPORT.md
ACTION: ADD
CONTENT_BEGIN
[complete file contents go here]
CONTENT_END
@@@SWARM_FILE_END@@@
- For modifications to EXISTING files only, use a conventional unified Git diff inside the patch markers below. Do not include artifact files again in the diff.
@@@SWARM_PATCH_BEGIN@@@
diff --git a/relative/path b/relative/path
... unified diff for existing files only ...
@@@SWARM_PATCH_END@@@
- Do not put `+`/`-` diff prefixes before lines inside a SWARM_FILE content block. The content block is the literal complete file.
- Do not add backslashes to the ends of protocol lines. Do not put the outer protocol blocks inside Markdown code fences.
- If essential local source is missing, return a SWARM_NEED_FILES block instead of NO PATCH. The harness will retrieve the requested files locally and send a focused addendum.
- Use this exact request format (no Markdown fence around outer markers):
@@@SWARM_NEED_FILES_BEGIN@@@
REASON: Explain what cannot be verified without the requested source.
PATH: CullingService.cs
PATH: LargeFile.cs | LINES: 120-260
@@@SWARM_NEED_FILES_END@@@
- Request no more than 8 files per round. Use exact paths from the project inventory. Add a line range for large files.
- If you have enough context and no file change is proposed, state NO PATCH.
Do not claim that a patch was applied or a build was run. The local harness will generate/validate the final patch independently.
"@
    $maxWorkerPromptCharacters = 40000
    if ($script:CurrentPrompt.Length -gt $maxWorkerPromptCharacters) {
        throw ("{0} prompt is {1:N0} characters, above the {2:N0}-character safety limit. Reduce assignment verbosity or Lead-selected context. No worker prompt was pasted or sent." -f $role,$script:CurrentPrompt.Length,$maxWorkerPromptCharacters)
    }
    Set-PromptPreview
    Add-Log ("Built worker prompt for {0}: {1:N0}/{2:N0} characters." -f $role,$script:CurrentPrompt.Length,$maxWorkerPromptCharacters)
}

function Get-SwarmFileRequests {
    param([Parameter(Mandatory=$true)][string]$Text)
    $requests = New-Object System.Collections.Generic.List[object]
    $reason = ''
    $blocks = [Regex]::Matches($Text, '(?is)@@@SWARM_NEED_FILES_BEGIN@@@[ \t\\]*\s*(.*?)\s*@@@SWARM_NEED_FILES_END@@@[ \t\\]*')
    if ($blocks.Count -gt 0) {
        foreach ($block in $blocks) {
            $body = [Regex]::Replace($block.Groups[1].Value, '(?m)\\+[ \t]*\r?$', '')
            $reasonMatch = [Regex]::Match($body, '(?im)^\s*REASON\s*:\s*(?<value>.+)$')
            if ($reasonMatch.Success -and -not $reason) { $reason = $reasonMatch.Groups['value'].Value.Trim() }
            foreach ($line in ($body -split '\r?\n')) {
                $pathMatch = [Regex]::Match($line, '(?im)^[ \t]*(?:[-*][ \t]*)?PATH[ \t]*:[ \t]*(?<path>[^|\r\n]+?)(?:[ \t]*\|[ \t]*LINES[ \t]*:[ \t]*(?<lines>\d+[ \t]*-[ \t]*\d+))?[ \t\\]*$')
                if (-not $pathMatch.Success) { continue }
                $rawPath = $pathMatch.Groups['path'].Value.Trim().Trim('`').Trim('"').Trim("'")
                $rawPath = $rawPath.Replace('\.','.').TrimEnd([char[]]@([char]92,[char]47,[char]32,[char]9))
                if ([string]::IsNullOrWhiteSpace($rawPath)) { continue }
                $normalized = @(ConvertTo-ProjectRelativePaths -Values @($rawPath))
                if ($normalized.Count -ne 1) { throw "File request '$rawPath' did not resolve to exactly one project file." }
                $startLine = 0; $endLine = 0
                if ($pathMatch.Groups['lines'].Success) {
                    $parts = $pathMatch.Groups['lines'].Value -split '-'
                    $startLine = [int]$parts[0]; $endLine = [int]$parts[1]
                    if ($startLine -lt 1 -or $endLine -lt $startLine -or ($endLine - $startLine + 1) -gt 500) {
                        throw "Invalid line range '$($pathMatch.Groups['lines'].Value)' for '$($normalized[0])'. Use an inclusive range of 1-500 lines."
                    }
                }
                $requests.Add([pscustomobject]@{ Path=$normalized[0]; StartLine=$startLine; EndLine=$endLine })
            }
        }
        if ($requests.Count -eq 0) { throw 'A SWARM_NEED_FILES block was found, but it contained no valid PATH lines.' }
    }
    else {
        # Compatibility with older worker replies that say "Required context to
        # continue" and list exact filenames, but predate the machine-readable
        # request protocol. Only infer files from the explicit missing-context section.
        $legacySection = [Regex]::Match($Text, '(?is)(?:required context to continue|files required to continue|missing source context|source files needed|files still needed|please provide these exact files|additional source files required)(.*?)(?=\r?\n\s*(?:\*\*Final disposition|\*\*Tests|#{1,6}\s|$))')
        if ($legacySection.Success) {
            $candidates = [Regex]::Matches($legacySection.Groups[1].Value, '(?i)(?<path>[A-Za-z0-9_.\\/-]+\.(?:cs|csproj|fsproj|vbproj|md|json|xml|props|targets|hlsl|glsl|fx|toml|ya?ml))')
            foreach ($candidate in $candidates) {
                $rawPath = $candidate.Groups['path'].Value.Trim().Replace('\.','.')
                try {
                    $normalized = @(ConvertTo-ProjectRelativePaths -Values @($rawPath))
                    if ($normalized.Count -eq 1 -and -not (@($requests | Where-Object { $_.Path -ieq $normalized[0] }).Count)) {
                        $requests.Add([pscustomobject]@{ Path=$normalized[0]; StartLine=0; EndLine=0 })
                    }
                } catch { }
                if ($requests.Count -ge 8) { break }
            }
            if ($requests.Count -gt 0) { $reason = 'Automatically extracted exact filenames from the worker''s legacy missing-context section.' }
        }
    }
    if ($requests.Count -gt 8) { throw "A worker may request at most 8 files per round; this response requested $($requests.Count)." }
    $seen = @{}
    foreach ($request in $requests) {
        $key = $request.Path.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { throw "Duplicate local file request: $($request.Path)" }
        $seen[$key] = $true
    }
    return [pscustomobject]@{ Reason=$reason; Files=@($requests.ToArray()) }
}

function Build-WorkerContextAddendum {
    Ensure-Project
    $role = Get-RoleName
    if ($role -ne 'Lead' -and $role -ne 'Merge Manager' -and $role -notmatch '^Worker [0-9]+$') { throw 'Select Lead, a worker, or Merge Manager that requested additional files.' }
    if (-not $script:WorkerFileRequests.ContainsKey($role) -or @($script:WorkerFileRequests[$role].Files).Count -eq 0) {
        throw "$role has no pending local file request. Import a response containing SWARM_NEED_FILES first."
    }
    $round = 0
    if ($script:WorkerFileRequestRounds.ContainsKey($role)) { $round = [int]$script:WorkerFileRequestRounds[$role] }
    if ($round -ge 3) { throw "$role has already received three context addenda. Review its remaining request manually before continuing." }

    $agentWorkspace = Ensure-AgentWorkspace -Role $role
    $agentProjectRoot = [string]$agentWorkspace.ProjectRoot
    $workspaceDescription = Get-AgentWorkspaceDescription -Role $role
    $budget = 20000
    $builder = New-Object System.Text.StringBuilder
    $includedPaths = New-Object System.Collections.Generic.List[string]
    $omitted = New-Object System.Collections.Generic.List[string]
    foreach ($request in @($script:WorkerFileRequests[$role].Files)) {
        $fullPath = Join-Path $agentProjectRoot $request.Path
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { throw "Requested file disappeared from the imported snapshot: $($request.Path)" }
        $fileItem = Get-Item -LiteralPath $fullPath
        if ($request.StartLine -gt 0) {
            # Stream the file and retain only the requested bounded line range;
            # this permits focused excerpts from large source files without
            # loading the entire file into the prompt or memory at once.
            $skipCount = [int]$request.StartLine - 1
            $takeCount = [int]$request.EndLine - [int]$request.StartLine + 1
            $rangeLines = @(Get-Content -LiteralPath $fullPath -Encoding UTF8 | Select-Object -Skip $skipCount -First $takeCount)
            if ($rangeLines.Count -eq 0) { throw "Requested start line $($request.StartLine) is beyond the end of $($request.Path)." }
            $actualEndLine = $request.StartLine + $rangeLines.Count - 1
            $content = $rangeLines -join "`r`n"
            $rangeLabel = "lines $($request.StartLine)-$actualEndLine (requested maximum $($request.EndLine))"
        }
        else {
            if ($fileItem.Length -gt 1048576) { $omitted.Add("$($request.Path) (file is $($fileItem.Length.ToString('N0')) bytes; over the 1 MiB whole-file safety limit; request a focused LINES range)"); continue }
            $content = Get-Content -LiteralPath $fullPath -Raw -Encoding UTF8
            $lineCount = [Regex]::Split($content, '\r?\n').Count
            $rangeLabel = "complete file ($lineCount lines)"
        }
        $chunk = "`r`n===== REQUESTED SOURCE FILE: $($request.Path) | $rangeLabel =====`r`n$content`r`n===== END REQUESTED SOURCE FILE =====`r`n"
        if (($builder.Length + $chunk.Length) -gt $budget) {
            $omitted.Add("$($request.Path) ($($chunk.Length.ToString('N0')) chars; exceeds remaining addendum budget; request a narrower LINES range)")
            continue
        }
        [void]$builder.Append($chunk)
        $includedPaths.Add($request.Path)
    }
    if ($includedPaths.Count -eq 0) {
        $detail = if ($omitted.Count -gt 0) { $omitted -join '; ' } else { 'No requested file contents could be included.' }
        throw "No requested source files fit the $budget-character addendum budget. Ask the worker for focused line ranges. $detail"
    }
    $omittedText = if ($omitted.Count -gt 0) { $omitted -join "`r`n" } else { '(none)' }
    $repoRef = if ($script:ProjectSourceType -eq 'GitHub') { "$($script:GitHubRepositoryUrl) | branch $($script:GitHubBranch)" } else { '(local folder)' }
    if ($role -eq 'Lead') {
        $continuationInstructions = @'
Continue the original planning task. Use the newly supplied files from your dedicated pinned clone together with your existing conversation context to determine the relevant project areas, specialist roles, worker count, and assignments. Do not claim to have inspected any omitted file. If more essential source is still missing, return another SWARM_NEED_FILES block with exact project-relative paths and focused line ranges. Otherwise produce the complete required SWARM_PLAN, SHARED_CONTEXT, and ASSIGNMENT blocks from your original instructions. Keep file paths exact as shown in the inventory, and do not include trailing backslashes.
'@
    }
    elseif ($role -eq 'Merge Manager') {
        $continuationInstructions = @'
Continue the original Merge Manager review using the newly supplied files from your dedicated pinned clone together with your existing conversation context and worker changes. Do not claim to have inspected any omitted file. If more essential source is still missing, return another SWARM_NEED_FILES block using exact project-relative paths and focused line ranges. Otherwise finish the independent verification and integration decision. For approved new text files, return complete SWARM_FILE artifact blocks; for approved existing-file modifications, return valid unified diffs. If no change is safe, return NO APPROVED PATCH. State exactly which additional files you inspected.
'@
    }
    else {
        $continuationInstructions = @'
Continue your original worker assignment using the newly supplied files from your dedicated pinned clone together with your existing conversation context. Do not claim to have inspected any omitted file. If more essential files are still missing, return another SWARM_NEED_FILES block using exact project-relative paths and focused line ranges. Otherwise complete the original deliverable using the normal SWARM_FILE artifact format for new text files, or a unified diff for existing-file changes. Do not repeat the full investigation unless the new source changes your conclusions. State exactly which additional files you inspected.
'@
    }
    $script:CurrentPrompt = @"
SOURCE CONTEXT ADDENDUM FOR $role

This is a follow-up to your existing task, not a new task. The harness read the following exact file contents from this agent's dedicated pinned local clone:
Repository reference: $repoRef
$workspaceDescription
Local baseline: $(Get-GitBaselineText -Path $agentProjectRoot)

$($builder.ToString())

Files that did not fit this addendum and were NOT supplied:
$omittedText

$continuationInstructions
"@
    if ($script:CurrentPrompt.Length -gt 40000) { throw "Context addendum prompt is $($script:CurrentPrompt.Length) characters, above the 40,000-character message limit." }
    if (-not $script:WorkerSourcePaths) { $script:WorkerSourcePaths = @{} }
    if (-not $script:WorkerSourcePaths.ContainsKey($role)) { $script:WorkerSourcePaths[$role] = @() }
    $script:WorkerSourcePaths[$role] = @($script:WorkerSourcePaths[$role] + @($includedPaths.ToArray()) | Select-Object -Unique)
    if (-not $script:WorkerSourceContexts) { $script:WorkerSourceContexts = @{} }
    $script:WorkerSourceContexts[$role] = ([string]$script:WorkerSourceContexts[$role]) + $builder.ToString()
    $script:WorkerFileRequestRounds[$role] = $round + 1
    # Keep the request pending until the Lead/worker's follow-up response is
    # imported. This prevents a failed paste/send from silently clearing the
    # outstanding context dependency and allowing an incomplete merge.
    Set-PromptPreview
    Add-Log ("Built local source-context addendum for {0}: {1:N0} characters from {2} file(s); round {3}/3. The request remains pending until the follow-up response is imported." -f $role,$script:CurrentPrompt.Length,$includedPaths.Count,($round+1))
}

function Get-SwarmFileArtifacts {
    param([Parameter(Mandatory=$true)][string]$Text)

    $results = New-Object System.Collections.Generic.List[object]
    # ChatGPT sometimes copies Markdown hard-break backslashes at the ends of
    # protocol/header lines. Normalize only the artifact envelope and headers;
    # never rewrite file CONTENT, where a trailing backslash may be meaningful.
    $markerPattern = '(?is)@@@SWARM_FILE_BEGIN@@@[ \t\\]*\s*(.*?)\s*@@@SWARM_FILE_END@@@[ \t\\]*'
    $matches = [Regex]::Matches($Text, $markerPattern)
    foreach ($match in $matches) {
        $body = $match.Groups[1].Value
        $pathMatch = [Regex]::Match($body, '(?im)^[ \t]*(?:[-*][ \t]*)?PATH[ \t]*:[ \t]*(?<value>[^\r\n]+)')
        $actionMatch = [Regex]::Match($body, '(?im)^[ \t]*(?:[-*][ \t]*)?ACTION[ \t]*:[ \t]*(?<value>ADD|MODIFY)\b[ \t\\]*$')
        $contentMatch = [Regex]::Match($body, '(?is)CONTENT_BEGIN[ \t\\]*\r?\n(?<content>.*?)\r?\n[ \t\\]*CONTENT_END[ \t\\]*(?:\r?\n|$)')
        if (-not $pathMatch.Success) { throw 'A SWARM_FILE block is missing PATH:.' }
        if (-not $actionMatch.Success) {
            $actionLine = [Regex]::Match($body, '(?im)^[ \t]*(?:[-*][ \t]*)?ACTION[ \t]*:[ \t]*(?<value>[^\r\n]+)')
            $actionDetail = if ($actionLine.Success) { $actionLine.Groups['value'].Value.Trim() } else { '(ACTION field not found)' }
            throw "SWARM_FILE '$($pathMatch.Groups['value'].Value.Trim())' has an invalid ACTION field ('$actionDetail'). Use ACTION: ADD or ACTION: MODIFY on one line; trailing copy-format backslashes are accepted."
        }
        if (-not $contentMatch.Success) { throw "SWARM_FILE '$($pathMatch.Groups['value'].Value.Trim())' is missing a complete CONTENT_BEGIN / CONTENT_END section." }

        $rawPath = $pathMatch.Groups['value'].Value.Trim()
        $rawPath = $rawPath.TrimEnd([char[]]@([char]92,[char]32,[char]9))
        $rawPath = $rawPath.Trim().Trim('`').Trim('"').Trim("'")
        # Undo common Markdown escaping of the extension dot, then remove any
        # remaining hard-break slash accidentally attached to the filename.
        $rawPath = $rawPath.Replace('\.','.').TrimEnd([char[]]@([char]92,[char]47,[char]32,[char]9))
        $relative = $rawPath.Replace('\','/').Trim()
        while ($relative.StartsWith('./')) { $relative = $relative.Substring(2) }
        if ([string]::IsNullOrWhiteSpace($relative) -or $relative.StartsWith('/') -or $relative -match '^[A-Za-z]:' -or $relative -match '(^|/)\.\.(?:/|$)' -or $relative -match '(^|/)\.git(?:/|$)' -or $relative -match '(^|/)swarm-share(?:/|$)') {
            throw "Unsafe SWARM_FILE path: '$rawPath'. Use a project-relative path without '..', .git, or swarm-share."
        }
        $segments = @($relative -split '/')
        $projectLeaf = Split-Path -Path $script:ProjectRoot -Leaf
        if ($segments.Count -gt 1 -and $segments[0].Equals($projectLeaf,[StringComparison]::OrdinalIgnoreCase)) {
            $relative = ($segments[1..($segments.Count-1)] -join '/')
            Add-Log "Normalized SWARM_FILE path '$rawPath' to active-project-relative '$relative'."
        }
        $fullPath = [IO.Path]::GetFullPath((Join-Path $script:ProjectRoot ($relative.Replace('/','\'))))
        $projectPrefix = $script:ProjectRoot.TrimEnd('\') + '\'
        if (-not $fullPath.StartsWith($projectPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "SWARM_FILE path escapes the active project root: '$rawPath'." }
        $action = $actionMatch.Groups['value'].Value.ToUpperInvariant()
        if ($action -eq 'ADD' -and (Test-Path -LiteralPath $fullPath)) { throw "SWARM_FILE ACTION: ADD cannot overwrite existing file '$relative'. Use a reviewed unified diff for existing files." }
        if ($action -eq 'MODIFY') { throw "SWARM_FILE ACTION: MODIFY is not enabled in this version. Use a unified diff for existing file '$relative'." }
        $content = $contentMatch.Groups['content'].Value.Replace("`r`n","`n").Replace("`r","`n")
        if ([string]::IsNullOrWhiteSpace($content)) { throw "SWARM_FILE '$relative' has empty content." }
        $results.Add([pscustomobject]@{ Path=$relative; Action=$action; Content=$content })
    }

    if ($results.Count -eq 0) {
        throw 'No complete SWARM_FILE artifact block was found. Copy the entire worker response, including SWARM_FILE_BEGIN/END, PATH, ACTION, CONTENT_BEGIN and CONTENT_END.'
    }
    $seen = @{}
    foreach ($item in $results) {
        $key = $item.Path.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { throw "Duplicate SWARM_FILE artifact path '$($item.Path)' appears more than once in the same response." }
        $seen[$key] = $true
    }
    return @($results.ToArray())
}

function Assert-SwarmArtifactScope {
    param(
        [Parameter(Mandatory=$true)][object[]]$Artifacts,
        [Parameter(Mandatory=$true)][ValidateSet('Worker','Merge Manager')][string]$Role,
        [string]$WorkerName = ''
    )
    if ($Artifacts.Count -eq 0) { return }
    if ($null -eq $script:LatestLeadPlan) { throw 'Cannot validate artifact scope without an imported Lead plan.' }

    $allowed = @{}
    if ($Role -eq 'Worker') {
        if (-not $script:LatestLeadPlan.WorkerPermittedPaths.ContainsKey($WorkerName)) { throw "The Lead plan has no permitted-file scope for $WorkerName." }
        foreach ($path in @($script:LatestLeadPlan.WorkerPermittedPaths[$WorkerName])) { $allowed[([string]$path).ToLowerInvariant()] = $true }
    }
    else {
        foreach ($workerKey in $script:LatestLeadPlan.WorkerPermittedPaths.Keys) {
            foreach ($path in @($script:LatestLeadPlan.WorkerPermittedPaths[$workerKey])) { $allowed[([string]$path).ToLowerInvariant()] = $true }
        }
    }

    foreach ($artifact in $Artifacts) {
        $key = ([string]$artifact.Path).Replace('\','/').ToLowerInvariant()
        if (-not $allowed.ContainsKey($key)) {
            $scopeLabel = if ($Role -eq 'Worker') { $WorkerName } else { 'the union of Lead-approved worker scopes' }
            throw "Artifact '$($artifact.Path)' is outside $scopeLabel permitted-file scope. Allowed paths: $(@($allowed.Keys) -join ', ')."
        }
    }
}

function Get-ActiveProjectGitPrefix {
    Ensure-Project
    $repo = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if (-not $repo.IsRepository -or [string]::IsNullOrWhiteSpace($repo.Root)) { return '' }
    $repoRoot = [IO.Path]::GetFullPath($repo.Root).TrimEnd('\')
    $activeRoot = [IO.Path]::GetFullPath($script:ProjectRoot).TrimEnd('\')
    if ($activeRoot.Equals($repoRoot,[StringComparison]::OrdinalIgnoreCase)) { return '' }
    $repoPrefix = $repoRoot + '\'
    if (-not $activeRoot.StartsWith($repoPrefix,[StringComparison]::OrdinalIgnoreCase)) {
        throw "Active project root '$activeRoot' is not inside Git repository root '$repoRoot'."
    }
    return $activeRoot.Substring($repoPrefix.Length).Replace('\','/')
}

function Convert-ActiveProjectPathToGitPath {
    param([Parameter(Mandatory=$true)][string]$RelativePath)
    $path = $RelativePath.Replace('\','/').Trim()
    while ($path.StartsWith('./')) { $path = $path.Substring(2) }
    if ([string]::IsNullOrWhiteSpace($path) -or $path.StartsWith('/') -or $path -match '^[A-Za-z]:' -or $path -match '(^|/)\.\.(?:/|$)') {
        throw "Unsafe active-project-relative patch path: '$RelativePath'."
    }
    $prefix = Get-ActiveProjectGitPrefix
    if ([string]::IsNullOrWhiteSpace($prefix)) { return $path }
    if ($path.Equals($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Patch path '$RelativePath' refers to the active project directory, not a file." }
    if ($path.StartsWith($prefix + '/' + $prefix + '/',[StringComparison]::OrdinalIgnoreCase)) { throw "Patch path '$RelativePath' repeats the active project prefix '$prefix/'." }
    if ($path.StartsWith($prefix + '/',[StringComparison]::OrdinalIgnoreCase)) { return $path }
    return ($prefix + '/' + $path)
}

function Normalize-MergePatchPathsToRepositoryRoot {
    param([Parameter(Mandatory=$true)][string]$PatchText)
    $prefix = Get-ActiveProjectGitPrefix
    if ([string]::IsNullOrWhiteSpace($prefix)) { return $PatchText }

    $diffHeaderEvaluator = [System.Text.RegularExpressions.MatchEvaluator]{
        param([System.Text.RegularExpressions.Match]$m)
        $aPath = Convert-ActiveProjectPathToGitPath -RelativePath $m.Groups[1].Value
        $bPath = Convert-ActiveProjectPathToGitPath -RelativePath $m.Groups[2].Value
        return "diff --git a/$aPath b/$bPath"
    }
    $normalized = [Regex]::Replace($PatchText, '(?m)^diff --git a/(.+?) b/(.+?)\s*$', $diffHeaderEvaluator)
    $fileHeaderEvaluator = [System.Text.RegularExpressions.MatchEvaluator]{
        param([System.Text.RegularExpressions.Match]$m)
        $marker = $m.Groups[1].Value
        $side = $m.Groups[2].Value
        $rawPath = $m.Groups[3].Value
        $tail = $m.Groups[4].Value
        if ($rawPath -eq '/dev/null') { return "$marker /dev/null$tail" }
        $path = Convert-ActiveProjectPathToGitPath -RelativePath $rawPath
        return "$marker $side/$path$tail"
    }
    $normalized = [Regex]::Replace($normalized, '(?m)^(---|\+\+\+) ([ab])/(.+?)(\t.*)?$', $fileHeaderEvaluator)
    return $normalized
}

function Convert-SwarmFileArtifactsToPatch {
    param([Parameter(Mandatory=$true)][object[]]$Artifacts)

    $patches = New-Object System.Collections.Generic.List[string]
    foreach ($artifact in $Artifacts) {
        if ($artifact.Action -ne 'ADD') { throw "Unsupported SWARM_FILE action '$($artifact.Action)' for '$($artifact.Path)'" }
        $fullPath = Join-Path $script:ProjectRoot ($artifact.Path.Replace('/','\'))
        if (Test-Path -LiteralPath $fullPath) { throw "Cannot generate an ADD patch because '$($artifact.Path)' already exists. No project files were changed." }

        $content = ([string]$artifact.Content).Replace("`r`n","`n").Replace("`r","`n")
        if (-not $content.EndsWith("`n")) { $content += "`n" }
        $lines = New-Object System.Collections.Generic.List[string]
        $reader = New-Object System.IO.StringReader($content)
        try {
            while ($null -ne ($line = $reader.ReadLine())) { $lines.Add($line) }
        }
        finally { $reader.Dispose() }
        if ($lines.Count -eq 0) { throw "Cannot create an empty file from SWARM_FILE '$($artifact.Path)'." }

        # Git apply operates from the repository root even when invoked with
        # -C pointing at a nested active project directory. Prefix artifact paths
        # with the active project's path relative to the repository root.
        $path = Convert-ActiveProjectPathToGitPath -RelativePath ([string]$artifact.Path)
        $builder = New-Object System.Text.StringBuilder
        [void]$builder.Append("diff --git a/$path b/$path`n")
        [void]$builder.Append("new file mode 100644`n")
        [void]$builder.Append("--- /dev/null`n")
        [void]$builder.Append("+++ b/$path`n")
        [void]$builder.Append("@@ -0,0 +1,$($lines.Count) @@`n")
        foreach ($line in $lines) { [void]$builder.Append('+' + $line + "`n") }
        $patches.Add($builder.ToString())
    }
    return ($patches -join "`n")
}

function Get-MergeSourceEvidence {
    param([int]$MaxCharacters = 14000)
    if ($null -eq $script:LatestLeadPlan) { return '(No parsed Lead plan is available; source evidence could not be reconstructed.)' }

    # Reuse only source text that the harness actually embedded or retrieved
    # from the imported local snapshot. This preserves bounded excerpts requested
    # from large files instead of silently claiming a whole file was supplied.
    $byPath = @{}
    $orderedKeys = New-Object System.Collections.Generic.List[string]
    $roles = @()
    for ($i=1; $i -le [int]$script:LatestLeadPlan.WorkerCount; $i++) { $roles += "Worker $i" }
    $roles += 'Lead'
    foreach ($role in $roles) {
        if (-not $script:WorkerSourceContexts -or -not $script:WorkerSourceContexts.ContainsKey($role)) { continue }
        $contextText = [string]$script:WorkerSourceContexts[$role]

        $fullMatches = [Regex]::Matches($contextText, '(?s)===== FILE: (?<path>[^\r\n]+) =====\r?\n(?<content>.*?)\r?\n===== END FILE =====')
        foreach ($match in $fullMatches) {
            $path = $match.Groups['path'].Value.Trim()
            if (-not $path) { continue }
            $key = $path.ToLowerInvariant()
            if (-not $byPath.ContainsKey($key)) {
                $byPath[$key] = [pscustomobject]@{ Path=$path; FullContent=$null; Ranges=(New-Object System.Collections.Generic.List[object]) }
                $orderedKeys.Add($key)
            }
            $byPath[$key].FullContent = $match.Groups['content'].Value
        }

        $rangeMatches = [Regex]::Matches($contextText, '(?s)===== REQUESTED SOURCE FILE: (?<meta>[^\r\n]+) =====\r?\n(?<content>.*?)\r?\n===== END REQUESTED SOURCE FILE =====')
        foreach ($match in $rangeMatches) {
            $meta = $match.Groups['meta'].Value.Trim()
            $metaParts = [Regex]::Split($meta, '\s*\|\s*', 2)
            $path = $metaParts[0].Trim()
            $range = if ($metaParts.Count -gt 1) { $metaParts[1].Trim() } else { 'requested excerpt' }
            if (-not $path) { continue }
            $key = $path.ToLowerInvariant()
            if (-not $byPath.ContainsKey($key)) {
                $byPath[$key] = [pscustomobject]@{ Path=$path; FullContent=$null; Ranges=(New-Object System.Collections.Generic.List[object]) }
                $orderedKeys.Add($key)
            }
            $duplicateRange = @($byPath[$key].Ranges | Where-Object { $_.Range -eq $range }).Count -gt 0
            if (-not $duplicateRange) { $byPath[$key].Ranges.Add([pscustomobject]@{ Range=$range; Content=$match.Groups['content'].Value }) }
        }
    }

    if ($orderedKeys.Count -eq 0) { return '(No original source contents or requested excerpts were recorded as supplied to Lead/workers; source verification is limited to their reports.)' }

    $builder = New-Object System.Text.StringBuilder
    $omitted = New-Object System.Collections.Generic.List[string]
    foreach ($key in $orderedKeys) {
        $entry = $byPath[$key]
        if ($null -ne $entry.FullContent) {
            $chunks = @([pscustomobject]@{ Range='complete file as originally embedded'; Content=$entry.FullContent })
        }
        else {
            $chunks = @($entry.Ranges.ToArray())
        }
        foreach ($chunk in $chunks) {
            $section = "`r`n===== ORIGINAL SOURCE EVIDENCE: $($entry.Path) | $($chunk.Range) =====`r`n$($chunk.Content)`r`n===== END ORIGINAL SOURCE EVIDENCE =====`r`n"
            if (($builder.Length + $section.Length) -gt $MaxCharacters) {
                $omitted.Add("$($entry.Path) | $($chunk.Range)")
                continue
            }
            [void]$builder.Append($section)
        }
    }
    if ($omitted.Count -gt 0) {
        [void]$builder.Append("`r`n===== SOURCE EVIDENCE OMITTED BY MERGE PROMPT BUDGET =====`r`n")
        foreach ($item in $omitted) { [void]$builder.Append('- ' + $item + "`r`n") }
        [void]$builder.Append('Do not claim these omitted contents were independently verified.' + "`r`n")
    }
    return $builder.ToString()
}

function Build-MergePrompt {
    Ensure-Project
    if ($null -eq $script:LatestLeadPlan) { throw 'Import the Lead response and its validated plan before building the Merge Manager prompt.' }
    $mergeWorkspace = Ensure-AgentWorkspace -Role 'Merge Manager'
    $mergeWorkspaceDescription = Get-AgentWorkspaceDescription -Role 'Merge Manager'

    $workerMaterials = New-Object System.Collections.Generic.List[string]
    $foundChangeMaterial = $false
    for ($i=1; $i -le [int]$script:LatestLeadPlan.WorkerCount; $i++) {
        $role = "Worker $i"
        if (-not $script:Responses.ContainsKey($role)) { throw "No imported response is available for $role. Import every worker response before building the merge prompt." }
        if ($script:WorkerFileRequests -and $script:WorkerFileRequests.ContainsKey($role)) { throw "$role has an outstanding request for local source files. send its prepared dedicated-clone addendum and import its completed response before merging." }
        $response = [string]$script:Responses[$role]
        $artifacts = @()
        if ($response -match '(?is)@@@SWARM_FILE_BEGIN@@@') { $artifacts = @(Get-SwarmFileArtifacts -Text $response) }
        $patchMatch = [Regex]::Match($response, '(?s)@@@SWARM_PATCH_BEGIN@@@\s*(.*?)\s*@@@SWARM_PATCH_END@@@')
        $summary = [Regex]::Replace($response, '(?s)@@@SWARM_PATCH_BEGIN@@@.*?@@@SWARM_PATCH_END@@@', '[Unified diff omitted here; see worker patch section below.]')
        $summary = [Regex]::Replace($summary, '(?s)@@@SWARM_FILE_BEGIN@@@.*?@@@SWARM_FILE_END@@@', '[Complete file artifact supplied below.]')
        if ($summary.Length -gt 5000) { $summary = $summary.Substring(0,5000) + "`r`n[Worker narrative truncated to keep the merge prompt compact.]" }
        $section = "===== $role FINDINGS =====`r`n$summary`r`n===== END $role FINDINGS =====`r`n"
        if ($artifacts.Count -gt 0) {
            $foundChangeMaterial = $true
            foreach ($artifact in $artifacts) {
                $section += "`r`n===== COMPLETE FILE ARTIFACT FROM $role =====`r`n@@@SWARM_FILE_BEGIN@@@`r`nPATH: $($artifact.Path)`r`nACTION: $($artifact.Action)`r`nCONTENT_BEGIN`r`n$($artifact.Content)`r`nCONTENT_END`r`n@@@SWARM_FILE_END@@@`r`n===== END FILE ARTIFACT =====`r`n"
            }
        }
        elseif ($patchMatch.Success -and $patchMatch.Groups[1].Value -match '(?m)^diff --git ') {
            $foundChangeMaterial = $true
            $section += "`r`n===== EXISTING-FILE PATCH FROM $role =====`r`n$($patchMatch.Groups[1].Value.Trim())`r`n===== END EXISTING-FILE PATCH =====`r`n"
        }
        else {
            $section += "`r`nNO MACHINE-READABLE CHANGESET WAS FOUND FOR $role. Treat its findings as research-only material; this is allowed when another worker supplies the task's change artifact. Do not invent a patch for this worker.`r`n"
        }
        $workerMaterials.Add($section)
    }
    if (-not $foundChangeMaterial) { Add-Log 'No worker supplied a machine-readable changeset; Merge Manager will perform a findings-only review and may return NO APPROVED PATCH.' }

    $state = Get-ProjectStateText
    $gitBaseline = Get-GitBaselineText
    $maxMergePromptCharacters = 60000
    $basePrompt = @"
You are the MERGE MANAGER for a supervised multi-chat coding swarm.

CANONICAL INTEGRATION PROJECT ROOT: $script:ProjectRoot`r`nMERGE MANAGER'S DEDICATED SOURCE WORKSPACE:`r`n$mergeWorkspaceDescription`r`nIMPORTANT PATH RULE: All artifact and diff paths are relative to this ACTIVE PROJECT ROOT, not the Git repository root. If this project root is the FPSBooster subfolder, the path is `SWARM_TEST_ARCHITECTURE.md`, NOT `FPSBooster/SWARM_TEST_ARCHITECTURE.md`.
OVERALL TASK: $($txtTask.Text.Trim())

CURRENT SHARED PROJECT STATE:
$state

LOCAL GIT BASELINE:
$gitBaseline

SOURCE EVIDENCE FROM THE ORIGINAL IMPORTED PROJECT SNAPSHOT:
The following source text was read by the harness from the agents' dedicated clones, all pinned to the same initial imported commit, including bounded excerpts later supplied through SWARM_NEED_FILES. The bundle may be smaller than the union of all agent contexts because of the merge-message budget. Use the actual ORIGINAL SOURCE EVIDENCE headings below to identify what is present. This is harness-supplied source evidence, not worker-authored summaries. If a relevant file/excerpt is omitted, explicitly mark that claim as not independently verified; do not claim a worker inspected any file unless its supplied context confirms it.

WORKER FINDINGS AND CHANGE MATERIAL:
$($workerMaterials -join "`r`n")

YOUR JOB:
1. Independently review every worker finding and proposed change for correctness, scope, source grounding, compatibility, and regressions.
2. Verify factual claims against the source evidence below, while respecting each worker's exact context coverage. Do not invent missing source facts. Worker findings may legitimately have no proposed patch; do not interpret that as an import failure.
3. Compare worker outputs for path consistency, duplicated files, overlapping changes, contradictory claims, and mismatched baselines.
4. All paths must be relative to the ACTIVE PROJECT ROOT above. Reject or correct any path that repeats the active folder name (for example, `FPSBooster/SWARM_TEST_ARCHITECTURE.md` when FPSBooster is already the active root).
5. For NEW text files, prefer complete SWARM_FILE artifact blocks. Do NOT hand-write unified diffs for new files. The local harness will generate a canonical Git patch and correct hunk counts from the approved complete content.
5a. Some workers may be research-only and may legitimately return findings with NO PATCH or NEEDS CONTEXT. Treat those findings as review evidence; do not require every worker to modify a file. If no safe change is warranted, return NO APPROVED PATCH with a clear explanation and no artifact/diff blocks.
6. For modifications to EXISTING files, return a conventional unified Git diff in SWARM_PATCH markers. Do not include a new-file artifact again in the diff.
7. If a worker's new-file diff is malformed but its complete intended file content is available in a SWARM_FILE block, review and return the full approved file as a SWARM_FILE block instead of reproducing the malformed diff.
8. Do not approve unverifiable claims as verified. You may retain appropriately caveated claims, or reject/shorten unsupported details.
9. Do not claim builds/tests passed unless actual execution evidence is supplied. Mark unrun verification NOT RUN.
10. Do not push, commit, access GitHub credentials, or request direct repository access.
11. You have a dedicated one-time local clone pinned to the same imported commit as every other agent. You cannot access its Windows path directly from this chat. If original source is missing or a claim needs independent verification, request exact project-relative paths using the SWARM_NEED_FILES block below; the harness reads them from YOUR Merge Manager clone. Do not ask for file uploads or use a newer remote revision.

SOURCE REQUEST FORMAT (only when essential):
@@@SWARM_NEED_FILES_BEGIN@@@
REASON: Explain what cannot be verified without the requested source.
PATH: CullingService.cs
PATH: LargeFile.cs | LINES: 120-260
@@@SWARM_NEED_FILES_END@@@

REQUIRED OUTPUT:
- Merge decision and a concise explanation of approved/rejected items.
- Source verification coverage: list which original files were supplied and which important claims remain unverified.
- Conflicts resolved and remaining concerns.
- For each approved NEW text file, return one complete artifact block in this exact format, with no Markdown fence around the outer markers:
@@@SWARM_FILE_BEGIN@@@
PATH: SWARM_TEST_REPORT.md
ACTION: ADD
CONTENT_BEGIN
[complete approved file contents]
CONTENT_END
@@@SWARM_FILE_END@@@
- For approved changes to EXISTING files only, return a syntactically valid unified diff between:
@@@SWARM_PATCH_BEGIN@@@
diff --git a/relative/path b/relative/path
... valid combined unified diff for existing files only ...
@@@SWARM_PATCH_END@@@
- A build/test checklist with anything not performed explicitly marked NOT RUN.

Do not produce `SWARM_PATCH` for new files that you have represented as `SWARM_FILE` blocks. Do not add `+` or `-` prefixes inside complete file content. Do not include a patch block if there are no approved existing-file changes. If no safe changes remain, state NO APPROVED PATCH and explain why.
"@

    $remainingForEvidence = $maxMergePromptCharacters - $basePrompt.Length - 1500
    if ($remainingForEvidence -lt 2500) {
        throw ("Worker material and merge instructions already use {0:N0} characters, leaving insufficient room for source evidence. Ask workers for more concise report artifacts before building the merge prompt." -f $basePrompt.Length)
    }
    $evidenceBudget = [Math]::Min(16000,$remainingForEvidence)
    $sourceEvidence = Get-MergeSourceEvidence -MaxCharacters $evidenceBudget
    $script:CurrentPrompt = $basePrompt + "`r`n`r`n===== ORIGINAL SOURCE EVIDENCE BUNDLE =====`r`n" + $sourceEvidence + "`r`n===== END ORIGINAL SOURCE EVIDENCE BUNDLE =====`r`n"
    if ($script:CurrentPrompt.Length -gt $maxMergePromptCharacters) {
        throw ("Merge Manager prompt is {0:N0} characters, above the {1:N0}-character safety limit. Reduce worker report size or Lead-selected context. No merge prompt was pasted or sent." -f $script:CurrentPrompt.Length,$maxMergePromptCharacters)
    }
    Set-PromptPreview
    Add-Log ("Built Merge Manager prompt: {0:N0}/{1:N0} characters; includes original source evidence selected for the workers." -f $script:CurrentPrompt.Length,$maxMergePromptCharacters)
}

function Set-PromptPreview {
    $rtbPrompt.Text = $script:CurrentPrompt
    $lblPromptLength.Text = "Prompt: $($script:CurrentPrompt.Length.ToString('N0')) characters"
}

function Copy-CurrentPrompt {
    if (-not $script:CurrentPrompt) { throw 'Build a prompt first.' }
    [System.Windows.Forms.Clipboard]::SetText($script:CurrentPrompt)
    Add-Log 'Prompt copied to clipboard.'
}

function Get-SelectedRegisteredWindow {
    $role = Get-RoleName
    if (-not $script:RegisteredWindows.ContainsKey($role)) { throw "No browser window is registered for $role." }
    $w = $script:RegisteredWindows[$role]
    if (-not [LocalChatSwarm.NativeWindows]::IsWindow($w.Handle)) {
        $script:RegisteredWindows.Remove($role)
        Update-RegisteredList
        throw "The registered window for $role no longer exists. Register it again."
    }
    return $w
}

function Activate-SelectedWindow {
    $w = Get-SelectedRegisteredWindow
    if ([LocalChatSwarm.NativeWindows]::IsIconic($w.Handle)) {
        Add-Log "$(Get-RoleName) is minimized. Restore it manually first; the harness will not restore or resize windows."
        return
    }
    $ok = [LocalChatSwarm.NativeWindows]::ActivateWindow($w.Handle)
    Start-Sleep -Milliseconds 180
    $foreground = [LocalChatSwarm.NativeWindows]::GetForegroundWindow()
    if (-not $ok -or $foreground -ne $w.Handle) {
        Add-Log "Windows did not confirm activation for $(Get-RoleName). Window placement was not changed. You may need to select it manually."
    }
    else { Add-Log "Activated $(Get-RoleName) without changing its position or size: $($w.Title)" }
}

function Focus-ComposerInWindow {
    param($Window)
    if ([LocalChatSwarm.NativeWindows]::IsIconic($Window.Handle)) {
        throw 'The selected browser window is minimized. Restore it manually first; the harness will not move or resize it.'
    }
    $activated = [LocalChatSwarm.NativeWindows]::ActivateWindow($Window.Handle)
    Start-Sleep -Milliseconds 180
    if ([LocalChatSwarm.NativeWindows]::GetForegroundWindow() -ne $Window.Handle) {
        throw 'The selected browser window did not become foreground. No keyboard input was sent.'
    }
    $targetName = ''
    $diagnostic = ''
    $focused = [LocalChatSwarm.NativeWindows]::FocusChatComposer($Window.Handle, [ref]$targetName, [ref]$diagnostic)
    if (-not $focused) {
        throw "Could not focus the ChatGPT message textbox without using the mouse.`r`n$diagnostic"
    }
    Start-Sleep -Milliseconds 80
    if ([LocalChatSwarm.NativeWindows]::GetForegroundWindow() -ne $Window.Handle) {
        throw 'The browser lost foreground focus. No keyboard input was sent.'
    }
    return $targetName
}

function Test-FocusSelectedComposer {
    $w = Get-SelectedRegisteredWindow
    $targetName = Focus-ComposerInWindow -Window $w
    Add-Log "Windows UI Automation focused '$targetName' for $(Get-RoleName). No mouse input or text was sent."
}

function Prepare-ThinkForMessage {
    param(
        [Parameter(Mandatory=$true)][string]$Role,
        [Parameter(Mandatory=$true)]$Window,
        [Parameter(Mandatory=$true)][bool]$Desired
    )

    $targetName = Focus-ComposerInWindow -Window $Window
    $thinkStatus = ''
    $thinkDiagnostic = ''
    $thinkOk = [LocalChatSwarm.NativeWindows]::ConfigureThinkForNextMessage(
        $Window.Handle, $Desired, [ref]$thinkStatus, [ref]$thinkDiagnostic)

    if ($thinkOk) {
        Add-Log "$Role message reasoning: $thinkStatus"
        # UI Automation may move keyboard focus while inspecting the composer.
        return (Focus-ComposerInWindow -Window $Window)
    }

    # Firefox can expose the Think control as an accessibility element without
    # exposing Invoke/Toggle/Selection patterns. Do not abort the entire swarm:
    # pause only this message and ask the user to set the visible per-message
    # option manually. The prompt is not pasted or submitted until confirmation.
    $settingLabel = if ($Desired) { 'ON' } else { 'OFF' }
    $manualMessage = @"
LocalChat Swarm could not change the Think setting for $Role through Firefox accessibility automation.

Requested setting: THINK $settingLabel

No prompt has been pasted or sent to this chat yet.

Please switch to the browser window for $Role and manually set the ChatGPT Think option to $settingLabel for the next message. Then return to this dialog and click Yes.

Click No to stop this send without submitting the prompt.

UI Automation detail:
$thinkDiagnostic
"@
    $answer = [System.Windows.Forms.MessageBox]::Show(
        $manualMessage,
        "Manual Think selection required - $Role",
        [System.Windows.Forms.MessageBoxButtons]::YesNo,
        [System.Windows.Forms.MessageBoxIcon]::Warning)
    if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) {
        throw "Think setting for $Role was not manually confirmed. No prompt was pasted or sent."
    }

    if (-not [LocalChatSwarm.NativeWindows]::IsWindow($Window.Handle)) {
        throw "The browser window for $Role closed before Think selection was confirmed. No prompt was sent."
    }
    $targetName = Focus-ComposerInWindow -Window $Window
    Add-Log "$Role Think $settingLabel manually confirmed by user. Composer refocused; continuing with this message."
    return $targetName
}

function Paste-PromptToWindow {
    if (-not $script:CurrentPrompt) { throw 'Build a prompt first.' }
    $role = Get-RoleName
    $w = Get-SelectedRegisteredWindow
    if ($script:RoleThinkModes.ContainsKey($role)) {
        $targetName = Prepare-ThinkForMessage -Role $role -Window $w -Desired ([bool]$script:RoleThinkModes[$role])
    }
    else {
        $targetName = Focus-ComposerInWindow -Window $w
    }
    [System.Windows.Forms.Clipboard]::SetText($script:CurrentPrompt)
    $sent = [LocalChatSwarm.NativeWindows]::SendPasteToForeground($w.Handle)
    if (-not $sent) { throw 'The registered browser stopped being the foreground window. Ctrl+V was not confirmed.' }
    $prefixLength = [Math]::Min(48,$script:CurrentPrompt.Length)
    $expectedPrefix = $script:CurrentPrompt.Substring(0,$prefixLength)
    $pasteStatus = ''
    $pasteDiagnostic = ''
    $pasteVerified = [LocalChatSwarm.NativeWindows]::WaitForComposerPopulated($w.Handle,$expectedPrefix,4000,[ref]$pasteStatus,[ref]$pasteDiagnostic)
    if (-not $pasteVerified) { throw "Paste into $role could not be verified. Enter was NOT sent.`r`n$pasteDiagnostic" }
    Add-Log "Verified prompt paste into $role after focusing '$targetName': $pasteStatus"
}

function Submit-EnterToWindow {
    $role = Get-RoleName
    $w = Get-SelectedRegisteredWindow
    if ([LocalChatSwarm.NativeWindows]::IsIconic($w.Handle)) {
        throw "$role is minimized. Restore it manually before submitting."
    }
    # Clicking the harness Submit button makes the harness foreground. Reactivate
    # the browser (without mouse movement or resizing) but deliberately do not
    # re-run UIA SetFocus: Firefox remembers the composer focus established by
    # Paste-PromptToWindow, and a second focus attempt previously caused misses.
    $activated = [LocalChatSwarm.NativeWindows]::ActivateWindow($w.Handle)
    Start-Sleep -Milliseconds 120
    if (-not $activated -or [LocalChatSwarm.NativeWindows]::GetForegroundWindow() -ne $w.Handle) {
        throw "The registered browser for $role could not be reactivated. Enter was not sent."
    }
    $sent = [LocalChatSwarm.NativeWindows]::SendEnterToForeground($w.Handle)
    if (-not $sent) { throw "Windows did not confirm Enter was sent to $role. The launch will stop here." }
    Add-Log "Enter sent to $role; waiting for ChatGPT submission confirmation."
    $status = ''
    $diagnostic = ''
    $verified = [LocalChatSwarm.NativeWindows]::WaitForMessageSubmission($w.Handle,8000,[ref]$status,[ref]$diagnostic)
    if (-not $verified) {
        throw ("Submission for {0} was NOT verified. The harness stopped before advancing to another agent.`r`n{1}`r`nInspect the browser. If the prompt remains in the composer, edit it or use the manual Send button. Do not blindly retry if it already appeared as a sent message." -f $role,$diagnostic)
    }
    Add-Log "$role submission verified: $status"
}

function Refresh-WindowList {
    $cmbWindows.Items.Clear()
    $script:SelectedWindowItems = @([LocalChatSwarm.NativeWindows]::GetVisibleWindows() | Where-Object { $_.Title -and $_.Title.Trim() -and $_.ProcessId -ne $PID })
    foreach ($w in $script:SelectedWindowItems) { [void]$cmbWindows.Items.Add($w) }
    if ($cmbWindows.Items.Count -gt 0) { $cmbWindows.SelectedIndex = 0 }
    Add-Log "Found $($cmbWindows.Items.Count) visible titled windows. Choose the browser window for the selected role."
}

function Resolve-FirefoxExecutable {
    if ($script:FirefoxPath -and (Test-Path -LiteralPath $script:FirefoxPath -PathType Leaf)) { return $script:FirefoxPath }
    $command = Get-Command firefox.exe -ErrorAction SilentlyContinue
    if ($command -and $command.Source -and (Test-Path -LiteralPath $command.Source)) {
        $script:FirefoxPath = $command.Source
        return $script:FirefoxPath
    }
    $registryKeys = @(
        'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\firefox.exe',
        'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\firefox.exe',
        'Registry::HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\firefox.exe'
    )
    foreach ($key in $registryKeys) {
        try {
            $reg = Get-Item -LiteralPath $key -ErrorAction Stop
            $candidate = [string]$reg.GetValue('')
            if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
                $script:FirefoxPath = $candidate
                return $script:FirefoxPath
            }
        } catch {}
    }
    $common = @(
        (Join-Path $env:ProgramFiles 'Mozilla Firefox\firefox.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Mozilla Firefox\firefox.exe'),
        (Join-Path $env:LOCALAPPDATA 'Mozilla Firefox\firefox.exe')
    )
    foreach ($candidate in $common) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $script:FirefoxPath = $candidate
            return $script:FirefoxPath
        }
    }

    $dialog = New-Object System.Windows.Forms.OpenFileDialog
    $dialog.Title = 'Locate Firefox (firefox.exe)'
    $dialog.Filter = 'Firefox executable (firefox.exe)|firefox.exe|Executable files (*.exe)|*.exe'
    $dialog.CheckFileExists = $true
    if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { throw 'Firefox executable was not selected.' }
    if ([IO.Path]::GetFileName($dialog.FileName) -ine 'firefox.exe') { throw 'Please select firefox.exe.' }
    $script:FirefoxPath = $dialog.FileName
    return $script:FirefoxPath
}

function Wait-ForNewFirefoxChatWindow {
    param([hashtable]$ExistingHandles,[int]$TimeoutSeconds=60)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $seenNewFirefox = $false
    while ((Get-Date) -lt $deadline) {
        [System.Windows.Forms.Application]::DoEvents()
        $windows = @([LocalChatSwarm.NativeWindows]::GetVisibleWindows() | Where-Object { $_.ProcessName -ieq 'firefox' })
        $newWindows = @($windows | Where-Object { -not $ExistingHandles.ContainsKey([string]$_.Handle.ToInt64()) })
        if ($newWindows.Count -gt 0) { $seenNewFirefox = $true }
        $chat = @($newWindows | Where-Object { $_.Title -match '(?i)ChatGPT.*Mozilla Firefox|ChatGPT' })
        if ($chat.Count -gt 0) {
            # In a one-at-a-time launch, the newest top-level Firefox window is the intended agent.
            return $chat[0]
        }
        Start-Sleep -Milliseconds 450
    }
    if ($seenNewFirefox) {
        throw "Firefox opened a new window, but its title did not identify a ChatGPT page within $TimeoutSeconds seconds. Refresh the window list and check Firefox manually."
    }
    throw "No new Firefox window was detected within $TimeoutSeconds seconds. Check that Firefox is installed and can open a new window."
}

function Open-NewTemporaryChatWindow {
    param([string]$Role)
    $firefox = Resolve-FirefoxExecutable
    $before = @{}
    foreach ($window in @([LocalChatSwarm.NativeWindows]::GetVisibleWindows() | Where-Object { $_.ProcessName -ieq 'firefox' })) {
        $before[[string]$window.Handle.ToInt64()] = $true
    }
    Add-Log "Opening a new Firefox Temporary Chat window for $Role."
    Start-Process -FilePath $firefox -ArgumentList @('--new-window', $script:TemporaryChatUrl) -ErrorAction Stop | Out-Null
    $window = Wait-ForNewFirefoxChatWindow -ExistingHandles $before -TimeoutSeconds 60
    Add-Log "Detected $Role temporary-chat candidate: $($window.Title) (HWND 0x$('{0:X}' -f $window.Handle.ToInt64())). Waiting for the ChatGPT composer."
    $deadline = (Get-Date).AddSeconds(45)
    $composerReady = $false
    while ((Get-Date) -lt $deadline) {
        [System.Windows.Forms.Application]::DoEvents()
        $targetName = ''
        $diagnostic = ''
        if ([LocalChatSwarm.NativeWindows]::FocusChatComposer($window.Handle, [ref]$targetName, [ref]$diagnostic)) {
            $composerReady = $true
            Add-Log "$Role composer is ready: $targetName."
            break
        }
        Start-Sleep -Milliseconds 500
    }
    if (-not $composerReady) { throw "$Role ChatGPT window opened, but its message composer did not become accessible within 45 seconds. Check sign-in/network state and retry." }
    return $window
}

function Confirm-TemporaryChatMode {
    param($Window,[string]$Role)
    $evidence = ''
    $diagnostic = ''
    $verified = [LocalChatSwarm.NativeWindows]::HasTemporaryChatIndicator($Window.Handle, [ref]$evidence, [ref]$diagnostic)
    $script:TemporaryChatStatus[$Role] = [pscustomobject]@{
        VerifiedByUIA = [bool]$verified
        Evidence = $evidence
        Diagnostic = $diagnostic
        UserConfirmed = $false
    }
    if ($verified) {
        Add-Log "$Role Temporary Chat indicator detected by UI Automation: '$evidence'."
        return
    }
    if ($Role -eq 'Lead' -and -not $script:TemporaryModeManuallyApproved) {
        $message = "Firefox opened $Role using:`r`n$script:TemporaryChatUrl`r`n`r`nHowever, Windows UI Automation could not verify the Temporary Chat indicator.`r`n`r`nBefore the Lead prompt is sent, inspect the new browser window. Does ChatGPT visibly show that Temporary Chat is ON?`r`n`r`nChoose Yes only after confirming the Temporary Chat indicator. Choose No to stop without sending the prompt.`r`n`r`nDiagnostic: $diagnostic"
        $answer = [System.Windows.Forms.MessageBox]::Show($message, 'Verify Temporary Chat', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning)
        if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { throw "Temporary Chat was not confirmed for $Role. No prompt was sent." }
        $script:TemporaryModeManuallyApproved = $true
        $script:TemporaryChatStatus[$Role].UserConfirmed = $true
        Add-Log 'User visually confirmed Temporary Chat mode for the Lead. The same URL will be used for every worker and Merge Manager chat.'
    }
    else {
        Add-Log "$Role was opened with the Temporary Chat URL, but its visible mode indicator was not exposed to UI Automation; it will be included in the final visual confirmation."
    }
}

function Confirm-AllNewAgentTemporaryModes {
    param([string[]]$Roles)
    $unverified = @()
    foreach ($role in $Roles) {
        if (-not $script:TemporaryChatStatus.ContainsKey($role)) {
            $unverified += $role
            continue
        }
        $status = $script:TemporaryChatStatus[$role]
        if (-not $status.VerifiedByUIA -and -not $status.UserConfirmed) { $unverified += $role }
    }
    if ($unverified.Count -eq 0) { return }
    $message = "The dashboard is now arranged. Windows UI Automation could not independently read the Temporary Chat indicator for:`r`n`r`n$($unverified -join ', ')`r`n`r`nPlease inspect those visible browser windows. Do ALL of them visibly show Temporary Chat mode?`r`n`r`nChoose Yes only after checking each listed window. Choose No to stop before any worker assignment is sent."
    $answer = [System.Windows.Forms.MessageBox]::Show($message, 'Confirm all worker Temporary Chats', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning)
    if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { throw 'Temporary Chat status was not confirmed for every new agent. No worker assignment prompts were sent.' }
    foreach ($role in $unverified) {
        if ($script:TemporaryChatStatus.ContainsKey($role)) { $script:TemporaryChatStatus[$role].UserConfirmed = $true }
    }
    $script:TemporaryAgentsManuallyConfirmed = $true
    Add-Log "User visually confirmed Temporary Chat mode for all UIA-unverified agent windows: $($unverified -join ', ')."
}

function Get-RoleThinkSetting {
    param([string]$Role)
    if ($script:RoleThinkModes.ContainsKey($Role)) { return [bool]$script:RoleThinkModes[$Role] }
    return $false
}

function Send-CurrentPromptToRole {
    param([string]$Role)
    $cmbRole.SelectedItem = $Role
    Paste-PromptToWindow
    Submit-EnterToWindow
    Add-Log "Submitted the prepared first message for $Role."
}

function Start-TemporaryLead {
    Ensure-Project
    if ([string]::IsNullOrWhiteSpace($txtTask.Text)) { throw 'Enter the overall task before starting the temporary Lead chat.' }
    # Resolve Firefox before clearing any active in-memory swarm state.
    $null = Resolve-FirefoxExecutable
    if ($script:RegisteredWindows.Count -gt 0) {
        $answer = [System.Windows.Forms.MessageBox]::Show('Start a fresh swarm session? Existing browser windows will remain open, but their current role registrations and in-memory task responses will be cleared. Continue?', 'Start fresh swarm', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Question)
        if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }
    }

    $script:Responses = @{}
    $script:LastLeadResponse = ''
    $script:LatestLeadPlan = $null
    $script:PlannedWorkerCount = 0
    $script:RoleThinkModes = @{}
    $script:SubmittedWorkerPrompts = @{}
    $script:WorkerSourceContexts = @{}
    $script:WorkerSourcePaths = @{}
    $script:WorkerFileRequests = @{}
    $script:WorkerFileRequestRounds = @{}
    $script:RegisteredWindows = @{}
    $script:TemporaryModeManuallyApproved = $false
    $script:TemporaryChatStatus = @{}
    $script:TemporaryAgentsManuallyConfirmed = $false
    Initialize-SwarmWorkspaceSet
    $leadWorkspace = Ensure-AgentWorkspace -Role 'Lead'
    $lstInbox.Items.Clear()
    $rtbImported.Clear()
    $rtbPatch.Clear()
    $rtbPrompt.Clear()
    $script:LatestPatchFile = ''
    $script:CurrentPrompt = ''
    $btnLaunchPlan.Enabled = $false
    $lblLeadPlanStatus.Text = 'Waiting for the Lead response and structured swarm plan.'
    $script:RoleThinkModes['Lead'] = [bool]$chkLeadThink.Checked

    $leadWindow = Open-NewTemporaryChatWindow -Role 'Lead'
    Confirm-TemporaryChatMode -Window $leadWindow -Role 'Lead'
    $script:RegisteredWindows['Lead'] = $leadWindow
    Update-RegisteredList
    $cmbRole.SelectedItem = 'Lead'
    $gitRepo = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if (-not $gitRepo.IsRepository) { Add-Log 'Continuing Lead setup without Git baseline; source research and planning are unaffected.' }
    Build-LeadPrompt
    Send-CurrentPromptToRole -Role 'Lead'
    Add-Log 'Lead planning prompt submitted in a fresh Temporary Chat. Copy the complete Lead response and import it under the Lead role; the harness will validate worker count, specialist roles, assignments, and Think preferences.'
    $script:Form.Activate()
}

function Arrange-RegisteredDashboard {
    param([string[]]$RoleOrder)
    $windows = @()
    foreach ($role in $RoleOrder) {
        if (-not $script:RegisteredWindows.ContainsKey($role)) { throw "Cannot tile dashboard: $role has no registered window." }
        $windows += $script:RegisteredWindows[$role]
    }
    $count = $windows.Count
    $screen = [System.Windows.Forms.Screen]::FromControl($script:Form)
    $workArea = $screen.WorkingArea
    $grid = Get-DashboardGrid -Count $count -AreaWidth $workArea.Width -AreaHeight $workArea.Height
    $failures = @()
    for ($i=0; $i -lt $count; $i++) {
        $cellIndex = if ($i -eq ($count - 1)) { ($grid.Columns * $grid.Rows) - 1 } else { $i }
        $rect = Get-DashboardCellRectangle -WorkArea $workArea -Grid $grid -CellIndex $cellIndex
        $diagnostic = ''
        $ok = [LocalChatSwarm.NativeWindows]::ArrangeWindow($windows[$i].Handle,[int]$rect.X,[int]$rect.Y,[int]$rect.Width,[int]$rect.Height,[ref]$diagnostic)
        if (-not $ok) { $failures += "$($RoleOrder[$i]): $diagnostic" }
        else {
            $windows[$i].Left=$rect.X; $windows[$i].Top=$rect.Y; $windows[$i].Width=$rect.Width; $windows[$i].Height=$rect.Height
        }
    }
    Add-Log ("Dashboard arranged on {0} ({1} columns x {2} rows, work area {3}x{4})." -f $screen.DeviceName,$grid.Columns,$grid.Rows,$workArea.Width,$workArea.Height)
    if ($failures.Count -gt 0) { throw ('Some windows could not be tiled: ' + ($failures -join '; ')) }
}

function Launch-AgentsFromLeadPlan {
    Ensure-Project
    if ($null -eq $script:LatestLeadPlan) { throw 'Import a valid Lead response containing the required structured swarm plan first.' }
    if (-not $script:RegisteredWindows.ContainsKey('Lead')) { throw 'No temporary Lead window is registered. Start a temporary Lead first.' }
    $count = [int]$script:LatestLeadPlan.WorkerCount
    foreach ($key in $script:LatestLeadPlan.ThinkModes.Keys) { $script:RoleThinkModes[$key] = [bool]$script:LatestLeadPlan.ThinkModes[$key] }

    # Create one isolated, pinned local clone for each worker and the Merge
    # Manager. The Lead clone was created before its first message. All clones
    # are copied from the already-imported local repository, never re-cloned
    # from the network, so every agent receives exactly the same baseline SHA.
    for ($i=1; $i -le $count; $i++) { $null = Ensure-AgentWorkspace -Role "Worker $i" }
    $null = Ensure-AgentWorkspace -Role 'Merge Manager'

    # Pre-build every unsent worker prompt before opening or rearranging any
    # browser windows. This makes context-limit/path problems fail early without
    # leaving a half-created swarm on the desktop.
    $workerPrompts = @{}
    $previousRole = Get-RoleName
    try {
        for ($i=1; $i -le $count; $i++) {
            $role = "Worker $i"
            if ($script:SubmittedWorkerPrompts.ContainsKey($role) -and $script:SubmittedWorkerPrompts[$role]) {
                Add-Log "$role prompt already marked submitted; no prompt rebuild required."
                continue
            }
            $cmbRole.SelectedItem = $role
            Build-WorkerPrompt
            $workerPrompts[$role] = [string]$script:CurrentPrompt
            Add-Log ("Preflight passed for {0}: prompt {1:N0} characters." -f $role,$script:CurrentPrompt.Length)
        }
    }
    finally {
        if ($previousRole) { $cmbRole.SelectedItem = $previousRole } else { $cmbRole.SelectedItem = 'Lead' }
    }

    # Persist each new registration immediately. If Firefox/UI Automation fails
    # partway through setup, clicking this button again resumes instead of
    # creating duplicate windows for roles that already exist.
    for ($i=1; $i -le $count; $i++) {
        $role = "Worker $i"
        $existing = $script:RegisteredWindows[$role]
        if ($null -ne $existing -and [LocalChatSwarm.NativeWindows]::IsWindow($existing.Handle)) {
            Add-Log "$role window already exists; reusing it."
            continue
        }
        $window = Open-NewTemporaryChatWindow -Role $role
        Confirm-TemporaryChatMode -Window $window -Role $role
        $script:RegisteredWindows[$role] = $window
        Update-RegisteredList
    }

    $mergeRole = 'Merge Manager'
    $existingMerge = $script:RegisteredWindows[$mergeRole]
    if ($null -eq $existingMerge -or -not [LocalChatSwarm.NativeWindows]::IsWindow($existingMerge.Handle)) {
        $mergeWindow = Open-NewTemporaryChatWindow -Role $mergeRole
        Confirm-TemporaryChatMode -Window $mergeWindow -Role $mergeRole
        $script:RegisteredWindows[$mergeRole] = $mergeWindow
        Update-RegisteredList
    }
    else { Add-Log 'Merge Manager window already exists; reusing it.' }

    $script:PlannedWorkerCount = $count
    $roleOrder = @('Lead') + @(1..$count | ForEach-Object { "Worker $_" }) + @('Merge Manager')
    Arrange-RegisteredDashboard -RoleOrder $roleOrder
    $verifyRoles = @(1..$count | ForEach-Object { "Worker $_" }) + @('Merge Manager')
    Confirm-AllNewAgentTemporaryModes -Roles $verifyRoles

    # Do not configure Merge Manager's Think setting during worker launch.
    # Firefox may expose the Think control without a UIA action pattern; this
    # must not block worker assignment. Its preference is applied (or manually
    # confirmed) immediately before the actual merge prompt is pasted later.
    Add-Log 'Merge Manager window is ready and remains blank. Its Think preference is deferred until the merge prompt is sent.'

    # Each worker receives its assignment as the first message in its fresh
    # temporary chat. A submitted-role ledger makes retries idempotent.
    for ($i=1; $i -le $count; $i++) {
        $role = "Worker $i"
        if ($script:SubmittedWorkerPrompts.ContainsKey($role) -and $script:SubmittedWorkerPrompts[$role]) {
            Add-Log "$role prompt was already submitted; skipping duplicate send."
            continue
        }
        $cmbRole.SelectedItem = $role
        if (-not $workerPrompts.ContainsKey($role)) {
            throw "$role has no prebuilt prompt. Re-import the Lead plan and retry; no prompt was submitted for this worker."
        }
        $script:CurrentPrompt = [string]$workerPrompts[$role]
        Set-PromptPreview
        Send-CurrentPromptToRole -Role $role
        $script:SubmittedWorkerPrompts[$role] = $true
    }

    $cmbRole.SelectedItem = 'Lead'
    Update-RegisteredList
    $cloneCount = @($script:AgentWorkspaces.Values | Where-Object { $_.IsClone }).Count
    Add-Log "Swarm launch complete: Lead + $count worker(s) + Merge Manager. Created $cloneCount isolated clones from the same pinned commit, fresh Temporary Chats, applied or manually confirmed per-message worker Think settings, tiled the dashboard, and submitted worker assignments. Merge Manager remains blank; its Think preference is deferred until the merge prompt is sent."
    $lblLeadPlanStatus.Text = "Swarm ready: $count worker(s) launched | Merge Manager waiting; Think will be configured when the merge prompt is sent | worker assignments submitted."
    $btnLaunchPlan.Enabled = $false
    $script:Form.Activate()
}

function Get-DashboardGrid {
    param(
        [int]$Count,
        [int]$AreaWidth,
        [int]$AreaHeight
    )
    if ($Count -lt 1) { throw 'At least one window is required to calculate a dashboard.' }

    $margin = 8
    $gap = 8
    $targetAspect = 1.65
    $best = $null
    $bestScore = [double]::PositiveInfinity

    for ($columns = 1; $columns -le $Count; $columns++) {
        $rows = [int][Math]::Ceiling($Count / [double]$columns)
        $cellWidth = [Math]::Floor(($AreaWidth - (2 * $margin) - (($columns - 1) * $gap)) / [double]$columns)
        $cellHeight = [Math]::Floor(($AreaHeight - (2 * $margin) - (($rows - 1) * $gap)) / [double]$rows)
        if ($cellWidth -le 0 -or $cellHeight -le 0) { continue }

        $cellAspect = $cellWidth / [double]$cellHeight
        $unused = ($columns * $rows) - $Count
        $score = [Math]::Abs([Math]::Log($cellAspect / $targetAspect)) + ($unused * 0.22)
        # Avoid extremely narrow columns when a slightly less square grid is available.
        if ($cellWidth -lt 360) { $score += ((360 - $cellWidth) / 360.0) * 0.55 }
        if ($cellHeight -lt 220) { $score += ((220 - $cellHeight) / 220.0) * 0.45 }

        if ($score -lt $bestScore) {
            $bestScore = $score
            $best = [pscustomobject]@{
                Columns = $columns
                Rows = $rows
                CellWidth = [int]$cellWidth
                CellHeight = [int]$cellHeight
                Margin = $margin
                Gap = $gap
                UnusedCells = $unused
            }
        }
    }

    if ($null -eq $best) { throw 'Could not calculate a usable dashboard grid for the current display.' }
    return $best
}

function Get-DashboardCellRectangle {
    param(
        [System.Drawing.Rectangle]$WorkArea,
        $Grid,
        [int]$CellIndex
    )
    $column = $CellIndex % $Grid.Columns
    $row = [int][Math]::Floor($CellIndex / [double]$Grid.Columns)
    $left = $WorkArea.Left + $Grid.Margin + ($column * ($Grid.CellWidth + $Grid.Gap))
    $top = $WorkArea.Top + $Grid.Margin + ($row * ($Grid.CellHeight + $Grid.Gap))
    $right = if ($column -eq ($Grid.Columns - 1)) { $WorkArea.Right - $Grid.Margin } else { $left + $Grid.CellWidth }
    $bottom = if ($row -eq ($Grid.Rows - 1)) { $WorkArea.Bottom - $Grid.Margin } else { $top + $Grid.CellHeight }
    return [System.Drawing.Rectangle]::new([int]$left, [int]$top, [int]($right-$left), [int]($bottom-$top))
}

function Auto-SetupChatGPTWindows {
    # Each matching top-level Firefox window is one agent. Background tabs inside
    # a single Firefox window are not separately exposed by top-level enumeration.
    Refresh-WindowList
    $chatWindows = @(
        $script:SelectedWindowItems |
            Where-Object { $_.ProcessName -ieq 'firefox' -and $_.Title -match '(?i)ChatGPT.*Mozilla Firefox' } |
            Sort-Object -Property @{ Expression = { [int]$_.Top } }, @{ Expression = { [int]$_.Left } }, @{ Expression = { [int]$_.ProcessId } }
    )

    $count = $chatWindows.Count
    if ($count -lt 3) {
        throw "Auto-setup found $count matching Firefox ChatGPT window(s). At least 3 separate windows are required: Lead, at least one Worker, and Merge Manager. Open separate ChatGPT windows, then try again."
    }
    $workerCount = $count - 2
    if ($workerCount -gt $script:MaxWorkers) {
        throw "Auto-setup found $count matching windows, which requires $workerCount workers. This build supports up to $script:MaxWorkers workers ($($script:MaxWorkers + 2) total windows). Close extra ChatGPT windows; no registrations or window positions were changed."
    }

    # Prepare role assignments using the windows' pre-arrangement positions.
    # The first/top-left window becomes Lead; the last/bottom-right becomes Merge.
    $newRegistrations = @{}
    $newRegistrations['Lead'] = $chatWindows[0]
    for ($i = 1; $i -lt ($count - 1); $i++) {
        $newRegistrations["Worker $i"] = $chatWindows[$i]
    }
    $newRegistrations['Merge Manager'] = $chatWindows[$count - 1]

    # The user explicitly invoked Auto-setup, so this is the one operation that
    # normalizes window states and tiles every matching browser into a dashboard.
    # Target the work area of the monitor containing the harness; it excludes the
    # Windows taskbar and avoids unexpectedly choosing a secondary display.
    $screen = [System.Windows.Forms.Screen]::FromControl($script:Form)
    $workArea = $screen.WorkingArea
    $grid = Get-DashboardGrid -Count $count -AreaWidth $workArea.Width -AreaHeight $workArea.Height
    $layoutFailures = @()

    for ($i = 0; $i -lt $count; $i++) {
        $window = $chatWindows[$i]
        # Reserve the final grid cell for the Merge Manager so it is always bottom-right.
        $cellIndex = if ($i -eq ($count - 1)) { ($grid.Columns * $grid.Rows) - 1 } else { $i }
        $rect = Get-DashboardCellRectangle -WorkArea $workArea -Grid $grid -CellIndex $cellIndex
        $diagnostic = ''
        $arranged = [LocalChatSwarm.NativeWindows]::ArrangeWindow(
            $window.Handle,
            [int]$rect.X,
            [int]$rect.Y,
            [int]$rect.Width,
            [int]$rect.Height,
            [ref]$diagnostic
        )
        if ($arranged) {
            $window.Left = $rect.X
            $window.Top = $rect.Y
            $window.Width = $rect.Width
            $window.Height = $rect.Height
        }
        else {
            $layoutFailures += "HWND 0x$('{0:X}' -f $window.Handle.ToInt64()) ($($window.Title)): $diagnostic"
        }
    }

    # Commit the new role mapping after the layout attempt. Even if an individual
    # OS window refuses to move, its role remains registered and the failure is logged.
    $script:RegisteredWindows = $newRegistrations
    $script:LatestLeadPlan = $null
    $script:PlannedWorkerCount = $workerCount
    $script:RoleThinkModes = @{}
    $script:SubmittedWorkerPrompts = @{}
    $btnLaunchPlan.Enabled = $false
    $lblLeadPlanStatus.Text = 'Manual existing-window setup active; no Lead plan is loaded.'
    $numWorkers.Value = $workerCount
    $cmbRole.SelectedItem = 'Lead'
    Update-RegisteredList

    Add-Log "Auto-setup registered $count Firefox ChatGPT windows: Lead + $workerCount worker(s) + Merge Manager."
    Add-Log ("Dashboard arranged on '{0}' ({1}x{2} grid, work area {3}x{4})." -f $screen.DeviceName,$grid.Columns,$grid.Rows,$workArea.Width,$workArea.Height)
    Add-Log 'Dashboard roles: Lead top-left; workers fill row-major cells; Merge Manager bottom-right.'
    for ($i = 0; $i -lt $count; $i++) {
        $role = if ($i -eq 0) { 'Lead' } elseif ($i -eq ($count - 1)) { 'Merge Manager' } else { "Worker $i" }
        $w = $chatWindows[$i]
        Add-Log ("  {0}: {1} | {2} | cell bounds ({3},{4},{5},{6})" -f $role,$w.ProcessName,$w.Title,$w.Left,$w.Top,$w.Width,$w.Height)
    }
    if ($grid.UnusedCells -gt 0) {
        Add-Log "Dashboard has $($grid.UnusedCells) unused grid cell(s); the Merge Manager remains in the bottom-right cell."
    }
    if ($layoutFailures.Count -gt 0) {
        Add-Log "WARNING: $($layoutFailures.Count) window(s) could not be arranged:"
        foreach ($failure in $layoutFailures) { Add-Log "  $failure" }
        Show-InfoMessage ("Auto-setup registered all $count windows, but $($layoutFailures.Count) could not be tiled. See Git & Activity for details.")
    }
    else {
        Add-Log 'Auto-setup complete. Matching browser windows were restored if minimized, resized, and tiled. Ordinary activation still never changes window placement.'
    }
}

function Register-SelectedWindow {
    if ($null -eq $cmbWindows.SelectedItem) { throw 'Refresh the window list and select a browser window.' }
    $role = Get-RoleName
    $w = $cmbWindows.SelectedItem
    $script:RegisteredWindows[$role] = $w
    Update-RegisteredList
    Add-Log "Registered $role -> $($w.ProcessName): $($w.Title) (PID $($w.ProcessId))."
}

function Unregister-SelectedWindow {
    $role = Get-RoleName
    if ($script:RegisteredWindows.ContainsKey($role)) {
        $script:RegisteredWindows.Remove($role)
        Update-RegisteredList
        Add-Log "Unregistered $role."
    }
}

function Update-RegisteredList {
    $lstRegistered.Items.Clear()
    foreach ($role in $script:Roles) {
        if ($script:RegisteredWindows.ContainsKey($role)) {
            $w = $script:RegisteredWindows[$role]
            [void]$lstRegistered.Items.Add("$role  ->  $($w.ProcessName) | $($w.Title) | 0x$('{0:X}' -f $w.Handle.ToInt64())")
        } else {
            [void]$lstRegistered.Items.Add("$role  ->  (not registered)")
        }
    }
}

function Build-LeadProceedWithoutRequestedFiles {
    param([Parameter(Mandatory=$true)]$Request)
    Ensure-Project
    $paths = @($Request.Files | ForEach-Object { $_.Path })
    $script:LeadSkippedFileRequests = @($script:LeadSkippedFileRequests + $paths | Select-Object -Unique)
    if ($script:WorkerFileRequests.ContainsKey('Lead')) { $script:WorkerFileRequests.Remove('Lead') }
    $pathList = if ($paths.Count -gt 0) { ($paths | ForEach-Object { '- ' + $_ }) -join "`r`n" } else { '(No paths recorded.)' }
    $reason = if (-not [string]::IsNullOrWhiteSpace([string]$Request.Reason)) { [string]$Request.Reason } else { '(No reason supplied.)' }
    $script:CurrentPrompt = @"
CONTINUE LEAD PLANNING WITHOUT THE REQUESTED SOURCE FILES

The user chose to proceed using the source context and project inventory already supplied. Do not stop the planning workflow or repeat this same pre-plan file request.

Your earlier request reason:
$reason

Files not supplied at the user's choice:
$pathList

Important limitations:
- You have NOT inspected the contents of the files listed above unless they were separately present in your earlier prompt.
- Do not claim to have read them, infer their implementation from filenames, or present unverified details as facts.
- Continue with a conservative plan based on the supplied context and exact project file inventory.
- Prefer discovery/research assignments that allow workers to request their own exact source files from the harness after their chats are created.
- Workers may still request additional local files when essential to complete their assigned investigation or implementation.
- If a requested file is critical to avoid an unsafe code change, assign a read-only investigation first instead of authorizing implementation based on assumptions.

Now complete the original planning task and return the required SWARM_PLAN, SHARED_CONTEXT, and ASSIGNMENT blocks. Keep all paths exact as shown in the project inventory, do not add backslashes before extensions, and do not add trailing backslashes to protocol lines.
"@
    Set-PromptPreview
    $script:LatestLeadPlan = $null
    $script:PlannedWorkerCount = 0
    $btnLaunchPlan.Enabled = $false
    $lblLeadPlanStatus.Text = 'Lead may continue using available context. Paste and submit the prepared continuation, then import its plan.'
    Add-Log ("User chose to proceed without supplying {0} Lead-requested file(s). The Lead continuation prompt is ready." -f $paths.Count)
}

function Resolve-LeadSourceRequest {
    param([Parameter(Mandatory=$true)]$Request)
    $paths = @($Request.Files | ForEach-Object { $_.Path })
    $pathLines = if ($paths.Count -gt 0) { ($paths | ForEach-Object { '  - ' + $_ }) -join "`r`n" } else { '  (none)' }
    $reason = if (-not [string]::IsNullOrWhiteSpace([string]$Request.Reason)) { [string]$Request.Reason } else { '(The Lead did not provide a reason.)' }
    $workspace = Ensure-AgentWorkspace -Role 'Lead'

    $cmbRole.SelectedItem = 'Lead'
    try {
        Build-WorkerContextAddendum
        $lblLeadPlanStatus.Text = 'Lead requested additional source. The harness prepared the addendum from the Lead-specific pinned clone; paste and submit the follow-up, then import the Lead plan.'
        Add-Log ("Automatically served Lead source request from its dedicated clone at {0}: {1}" -f $workspace.Commit,($paths -join ', '))
        [System.Windows.Forms.MessageBox]::Show('The Lead requested additional source. LocalChat Swarm read the requested files from the Lead''s dedicated pinned clone. The addendum is ready; paste and submit it in the existing Lead chat, then import the Lead''s follow-up.', 'Lead source context ready', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
    }
    catch {
        $detail = $_.Exception.Message
        $lblLeadPlanStatus.Text = "Lead source request needs attention: $detail"
        Add-Log "Could not prepare Lead source addendum: $detail"
        Show-ErrorMessage $detail
    }
}

function Import-ClipboardResponse {
    Ensure-Project
    $role = Get-RoleName
    $text = [System.Windows.Forms.Clipboard]::GetText()
    if ([string]::IsNullOrWhiteSpace($text)) { throw 'Clipboard is empty or does not contain text. Use ChatGPT Copy first.' }
    $timestamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $safeRole = $role -replace '[^A-Za-z0-9_-]', '_'
    $file = Join-Path $script:InboxRoot ("{0}_{1}.md" -f $timestamp,$safeRole)
    $text | Set-Content -LiteralPath $file -Encoding UTF8
    $script:Responses[$role] = $text
    $lstInbox.Items.Insert(0, "$role | $(Split-Path -Leaf $file)")
    $rtbImported.Text = $text
    Add-Log "Imported clipboard response for $role -> $file"
    if ($role -eq 'Lead') {
        $script:LastLeadResponse = $text
        $script:LatestLeadPlan = $null
        $btnLaunchPlan.Enabled = $false
        $leadNeedInfo = Get-SwarmFileRequests -Text $text
        if ($leadNeedInfo.Files.Count -gt 0) {
            $script:WorkerFileRequests['Lead'] = $leadNeedInfo
            $script:PlannedWorkerCount = 0
            Add-Log ("Lead requested {0} additional local source file(s): {1}" -f $leadNeedInfo.Files.Count,(@($leadNeedInfo.Files | ForEach-Object { $_.Path }) -join ', '))
            if ($leadNeedInfo.Reason) { Add-Log ("Lead source request reason: {0}" -f $leadNeedInfo.Reason) }
            Resolve-LeadSourceRequest -Request $leadNeedInfo
            return
        }
        if ($script:WorkerFileRequests.ContainsKey('Lead')) { $script:WorkerFileRequests.Remove('Lead') }
        try {
            $script:LatestLeadPlan = Parse-LeadSwarmPlan -Text $text
            $script:PlannedWorkerCount = [int]$script:LatestLeadPlan.WorkerCount
            $script:RoleThinkModes['Lead'] = [bool]$script:LatestLeadPlan.ThinkModes['Lead']
            $planPath = Join-Path $script:DataRoot ("lead_plan_{0}.json" -f (Get-Date -Format 'yyyyMMdd_HHmmss_fff'))
            $planJson = $script:LatestLeadPlan | ConvertTo-Json -Depth 8
            $planJson | Set-Content -LiteralPath $planPath -Encoding UTF8
            Add-Log "Parsed Lead plan saved locally: $planPath"
            $btnLaunchPlan.Enabled = $true
            Add-Log ("Lead plan accepted: {0} worker(s); Think settings: {1}." -f $script:PlannedWorkerCount, (($script:LatestLeadPlan.ThinkModes.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', '))
            $specialtyLog = @()
            for ($i=1; $i -le $script:PlannedWorkerCount; $i++) { $workerRole = "Worker $i"; $specialtyLog += "$workerRole=$($script:LatestLeadPlan.Specializations[$workerRole])" }
            Add-Log ("Lead specialist assignments: {0}." -f ($specialtyLog -join '; '))
            $workerThinkSummary = @()
            for ($i=1; $i -le $script:PlannedWorkerCount; $i++) {
                $workerThinkLabel = if ($script:LatestLeadPlan.ThinkModes["Worker $i"]) { 'Think' } else { 'Instant' }
                $workerThinkSummary += "W$i=$workerThinkLabel"
            }
            $mergeThinkSummary = if ($script:LatestLeadPlan.ThinkModes['Merge Manager']) { 'Think' } else { 'Instant' }
            $specialtySummary = @()
            for ($i=1; $i -le $script:PlannedWorkerCount; $i++) {
                $workerRole = "Worker $i"
                $specialtySummary += "W$i=$($script:LatestLeadPlan.Specializations[$workerRole])"
            }
            $lblLeadPlanStatus.Text = "Lead plan ready: $($script:PlannedWorkerCount) worker(s) | $($specialtySummary -join '; ') | $($workerThinkSummary -join ', ') | Merge=$mergeThinkSummary. Click Create workers + Merge."
        }
        catch {
            $script:PlannedWorkerCount = 0
            $detail = [string]$_.Exception.Message
            if ([string]::IsNullOrWhiteSpace($detail)) { $detail = 'Unknown plan parsing or context validation error.' }
            $lblLeadPlanStatus.Text = "Lead plan rejected: $detail"
            Add-Log "Lead response imported, but its swarm plan is invalid: $detail"
            Show-ErrorMessage ("Lead plan could not be imported:`r`n`r`n$detail`r`n`r`nThe response has been saved locally. You can correct the path or ask the Lead to regenerate only the invalid field, then import the corrected response.")
        }
    }
    if ($role -like 'Worker *') {
        $needInfo = Get-SwarmFileRequests -Text $text
        if ($needInfo.Files.Count -gt 0) {
            $script:WorkerFileRequests[$role] = $needInfo
            Add-Log ("{0} requested {1} additional source file(s) from its dedicated pinned clone: {2}" -f $role,$needInfo.Files.Count,(@($needInfo.Files | ForEach-Object { $_.Path }) -join ', '))
            if ($needInfo.Reason) { Add-Log ("{0} request reason: {1}" -f $role,$needInfo.Reason) }
        }
        elseif ($script:WorkerFileRequests -and $script:WorkerFileRequests.ContainsKey($role)) {
            $script:WorkerFileRequests.Remove($role)
        }
        $workerArtifacts = @()
        if ($text -match '(?is)@@@SWARM_FILE_BEGIN@@@') {
            $workerArtifacts = @(Get-SwarmFileArtifacts -Text $text)
            if ($workerArtifacts.Count -gt 0) { Assert-SwarmArtifactScope -Artifacts $workerArtifacts -Role 'Worker' -WorkerName $role }
        }
        $workerPatchMatch = [Regex]::Match($text, '(?s)@@@SWARM_PATCH_BEGIN@@@\s*(.*?)\s*@@@SWARM_PATCH_END@@@')
        $workerPatchCount = if ($workerPatchMatch.Success -and $workerPatchMatch.Groups[1].Value -match '(?m)^diff --git ') { 1 } else { 0 }
        if ($needInfo.Files.Count -gt 0) {
            try {
                $cmbRole.SelectedItem = $role
                Build-WorkerContextAddendum
                $lblLeadPlanStatus.Text = "$role requested more source; its dedicated clone was read and a follow-up addendum is ready. Paste and submit it, then import the completed response."
                Add-Log ("Automatically prepared $role's source addendum from its dedicated clone. No file upload or remote fetch is required.")
                [System.Windows.Forms.MessageBox]::Show("$role requested additional source. The harness retrieved it from that agent's dedicated pinned clone. The follow-up is ready; paste and submit it in the existing chat, then import the agent's completed response.", 'Agent source context ready', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
            }
            catch {
                $detail = $_.Exception.Message
                Add-Log ("Could not automatically prepare $role's requested source: $detail")
                Show-ErrorMessage $detail
            }
        }
        elseif ($workerArtifacts.Count -eq 0 -and $workerPatchCount -eq 0) {
            Add-Log ("Imported {0} as findings-only / NO PATCH evidence. No change set was supplied by this worker; its findings remain available to the Merge Manager." -f $role)
        }
        else { Add-Log ("Imported {0}: {1} complete file artifact(s), {2} unified diff block(s)." -f $role,$workerArtifacts.Count,$workerPatchCount) }
    }
    if ($role -eq 'Merge Manager') {
        $mergeNeedInfo = Get-SwarmFileRequests -Text $text
        if ($mergeNeedInfo.Files.Count -gt 0) {
            $script:WorkerFileRequests['Merge Manager'] = $mergeNeedInfo
            Add-Log ("Merge Manager requested {0} additional source file(s) from its dedicated pinned clone: {1}" -f $mergeNeedInfo.Files.Count,(@($mergeNeedInfo.Files | ForEach-Object { $_.Path }) -join ', '))
            if ($mergeNeedInfo.Reason) { Add-Log ("Merge Manager source request reason: {0}" -f $mergeNeedInfo.Reason) }
            try {
                $cmbRole.SelectedItem = 'Merge Manager'
                Build-WorkerContextAddendum
                $lblLeadPlanStatus.Text = 'Merge Manager requested additional source; its dedicated clone was read and a follow-up addendum is ready. Paste and submit it, then import the completed merge decision.'
                [System.Windows.Forms.MessageBox]::Show('Merge Manager requested additional source. The harness retrieved it from the Merge Manager dedicated pinned clone. The follow-up is ready; paste and submit it in the existing Merge Manager chat, then import its completed decision.', 'Merge source context ready', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
            }
            catch {
                $detail = $_.Exception.Message
                Add-Log "Could not automatically prepare Merge Manager source addendum: $detail"
                Show-ErrorMessage $detail
            }
            return
        }
        elseif ($script:WorkerFileRequests -and $script:WorkerFileRequests.ContainsKey('Merge Manager')) {
            $script:WorkerFileRequests.Remove('Merge Manager')
        }
        $generatedSegments = New-Object System.Collections.Generic.List[string]
        $mergeArtifacts = @()
        if ($text -match '(?is)@@@SWARM_FILE_BEGIN@@@') { $mergeArtifacts = @(Get-SwarmFileArtifacts -Text $text) }
        if ($mergeArtifacts.Count -gt 0) {
            Assert-SwarmArtifactScope -Artifacts $mergeArtifacts -Role 'Merge Manager'
            $generatedArtifactPatch = Convert-SwarmFileArtifactsToPatch -Artifacts $mergeArtifacts
            $generatedSegments.Add($generatedArtifactPatch)
            Add-Log ("Converted {0} approved complete-file artifact(s) into canonical unified Git patch hunks locally." -f $mergeArtifacts.Count)
        }
        $match = [Regex]::Match($text, '(?s)@@@SWARM_PATCH_BEGIN@@@\s*(.*?)\s*@@@SWARM_PATCH_END@@@')
        if ($match.Success -and $match.Groups[1].Value -match '(?m)^diff --git ') {
            $normalizedExistingPatch = Normalize-MergePatchPathsToRepositoryRoot -PatchText $match.Groups[1].Value.Trim()
            $generatedSegments.Add($normalizedExistingPatch)
        }
        if ($generatedSegments.Count -gt 0) {
            $patchPath = Join-Path $script:PatchRoot ("merge_{0}.patch" -f $timestamp)
            $utf8NoBom = New-Object -TypeName System.Text.UTF8Encoding -ArgumentList $false
            [IO.File]::WriteAllText($patchPath, ($generatedSegments -join "`r`n`r`n"), $utf8NoBom)
            $script:LatestPatchFile = $patchPath
            $rtbPatch.Text = Get-Content -LiteralPath $patchPath -Raw -Encoding UTF8
            Add-Log "Prepared local Merge Manager patch: $patchPath"
        } else {
            $script:LatestPatchFile = ''
            $rtbPatch.Clear()
            if ($text -match '(?im)NO APPROVED PATCH') {
                Add-Log 'Merge Manager explicitly rejected all changes (NO APPROVED PATCH). No local patch was prepared or applied.'
            }
            else {
                Add-Log 'Merge Manager response contained no approved SWARM_FILE artifact or SWARM_PATCH block. No local patch was prepared or applied.'
            }
        }
    }
}

function Validate-PatchPaths {
    param([string]$PatchText)
    $headers = [Regex]::Matches($PatchText, '(?m)^diff --git a/(.+?) b/(.+?)\s*$')
    if ($headers.Count -eq 0) { throw 'No diff --git file headers found.' }
    $prefix = Get-ActiveProjectGitPrefix
    foreach ($header in $headers) {
        foreach ($rawPath in @($header.Groups[1].Value,$header.Groups[2].Value)) {
            $repoRelative = $rawPath.Replace('\','/')
            if ([IO.Path]::IsPathRooted($repoRelative) -or $repoRelative -match '^[A-Za-z]:' -or $repoRelative -match '(^|/)\.\.(?:/|$)' -or $repoRelative -match '(^|/)\.git(?:/|$)') {
                throw "Patch contains an unsafe path: $rawPath"
            }
            if (-not [string]::IsNullOrWhiteSpace($prefix)) {
                if (-not $repoRelative.StartsWith($prefix + '/',[StringComparison]::OrdinalIgnoreCase)) {
                    throw "Patch path '$rawPath' is outside the active project '$prefix'. The patch must target files under '$prefix/'."
                }
                $activeRelative = $repoRelative.Substring($prefix.Length + 1)
                $activeSegments = @($activeRelative -split '/')
                if ($activeSegments.Count -gt 1 -and $activeSegments[0].Equals((Split-Path -Path $script:ProjectRoot -Leaf),[StringComparison]::OrdinalIgnoreCase)) {
                    throw "Patch path '$rawPath' repeats the active project folder after its repository prefix."
                }
            }
            else { $activeRelative = $repoRelative }
            if ([string]::IsNullOrWhiteSpace($activeRelative) -or $activeRelative -match '(^|/)\.\.(?:/|$)' -or $activeRelative -match '(^|/)\.git(?:/|$)') {
                throw "Patch path is not a safe file under the active project: $rawPath"
            }
            $full = [IO.Path]::GetFullPath((Join-Path $script:ProjectRoot ($activeRelative.Replace('/','\'))))
            $activePrefix = [IO.Path]::GetFullPath($script:ProjectRoot).TrimEnd('\') + '\'
            if (-not $full.StartsWith($activePrefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Patch path escapes active project root: $rawPath" }
        }
    }
    return $headers.Count
}

function Validate-MergePatch {
    Ensure-Project
    if (-not $script:LatestPatchFile -or -not (Test-Path -LiteralPath $script:LatestPatchFile)) { throw 'Import a Merge Manager response containing a patch first.' }
    $patchText = Get-Content -LiteralPath $script:LatestPatchFile -Raw -Encoding UTF8
    $fileCount = Validate-PatchPaths -PatchText $patchText
    $repo = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if (-not $repo.IsRepository) {
        throw 'This local project folder is not a Git repository. Research can run without Git, but patch validation/application needs a Git worktree. Either initialize Git in this folder or use Import GitHub to create a local Git clone. No files were changed.'
    }
    $result = Invoke-GitCapture -Arguments @('-C',$script:ProjectRoot,'apply','--check','--whitespace=nowarn',$script:LatestPatchFile)
    $rtbGitOutput.Text = $result.Output.Trim()
    if (-not $result.Available -or $result.ExitCode -ne 0) { Add-Log 'Patch validation FAILED. No files changed.'; throw "git apply --check failed:`r`n$($rtbGitOutput.Text)" }
    Add-Log "Patch validation passed. $fileCount file(s) in patch. No files changed."
    Show-InfoMessage "Patch validation passed for $fileCount file(s). No project files have been modified. Review the patch and click Apply only when ready."
}

function Apply-MergePatch {
    Ensure-Project
    if (-not $script:LatestPatchFile -or -not (Test-Path -LiteralPath $script:LatestPatchFile)) { throw 'No validated merge patch is available.' }
    $confirm = [System.Windows.Forms.MessageBox]::Show("Apply the latest Merge Manager patch to:`r`n$script:ProjectRoot`r`n`r`nMake sure you have a clean Git baseline and have reviewed the diff. Continue?", 'Confirm patch application', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning)
    if ($confirm -ne [System.Windows.Forms.DialogResult]::Yes) { return }
    $repo = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if (-not $repo.IsRepository) { throw 'This project is not a Git repository. Initialize Git or use a GitHub-imported project before applying a patch.' }
    $check = Invoke-GitCapture -Arguments @('-C',$script:ProjectRoot,'apply','--check','--whitespace=nowarn',$script:LatestPatchFile)
    if (-not $check.Available -or $check.ExitCode -ne 0) { throw "Patch no longer applies cleanly. No files changed.`r`n$($check.Output)" }
    $apply = Invoke-GitCapture -Arguments @('-C',$script:ProjectRoot,'apply','--whitespace=nowarn',$script:LatestPatchFile)
    if (-not $apply.Available -or $apply.ExitCode -ne 0) { throw "Patch application failed:`r`n$($apply.Output)" }
    Add-Log 'Merge patch applied. Review Git diff and build/test locally.'
    Refresh-GitStatus
    Show-InfoMessage 'Patch applied. Review the Git diff and run your project build/tests before accepting the change.'
}

function Invoke-GitRead {
    param([string[]]$Arguments)
    Ensure-Project
    $args = @('-C',$script:ProjectRoot) + @($Arguments)
    return Invoke-GitCapture -Arguments $args
}

function Refresh-GitStatus {
    $repo = Get-GitRepositoryRoot -Path $script:ProjectRoot
    if (-not $repo.Result.Available) {
        $rtbGitOutput.Text = 'Git is not installed. Local project research remains available.'
        Add-Log 'Git status unavailable: Git for Windows was not found.'
        return
    }
    if (-not $repo.IsRepository) {
        $rtbGitOutput.Text = 'This folder is not a Git repository. Research and swarm planning are available without Git. To enable Git-based patch validation/application, initialize a local repository or import from GitHub.'
        Add-Log 'Git status unavailable: selected folder is not a repository (this is not a project initialization error).'
        return
    }
    $result = Invoke-GitRead -Arguments @('status','--short','--branch')
    $rtbGitOutput.Text = $result.Output
    if ($result.ExitCode -eq 0) { Add-Log 'Git status refreshed.' } else { Add-Log "Git status failed: $($result.Output)" }
}

function Start-GitOperation {
    param([ValidateSet('pull','push')][string]$Operation)
    Ensure-Project
    if ($script:ProjectSourceType -eq 'GitHub') { throw 'GitHub-import sessions are local snapshots: remote pull/push is disabled. Export the final result as a ZIP.' }
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { throw 'Git for Windows is not installed or not on PATH.' }
    $confirmText = if ($Operation -eq 'pull') { 'Fetch and integrate remote changes into the current local branch?' } else { 'Push the current local branch to its configured remote? No AI or harness service receives your credentials.' }
    $answer = [System.Windows.Forms.MessageBox]::Show("$confirmText`r`n`r`n$script:ProjectRoot", "Confirm Git $Operation", [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Question)
    if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }
    $argsLine = "-C `"$script:ProjectRoot`" $Operation"
    Add-Log "Starting local Git $Operation. Git Credential Manager may open its own sign-in UI."
    $process = Start-Process -FilePath $git.Source -ArgumentList $argsLine -Wait -PassThru
    Add-Log "Git $Operation exited with code $($process.ExitCode)."
    Refresh-GitStatus
}

function Open-StateFile {
    Ensure-Project
    Start-Process -FilePath notepad.exe -ArgumentList @("`"$script:StateFile`"")
}

function Open-ProjectFolder {
    Ensure-Project
    Start-Process -FilePath explorer.exe -ArgumentList @("`"$script:ProjectRoot`"")
}

# ------------------------------ GUI -----------------------------------------
$form = New-Object System.Windows.Forms.Form
$script:Form = $form
$form.Text = "LocalChat Swarm v0.4.4 - PowerShell / Windows Forms"
$form.StartPosition = 'CenterScreen'
$form.Size = New-Object System.Drawing.Size(1260, 900)
$form.MinimumSize = New-Object System.Drawing.Size(1100, 760)
$form.Font = New-Object System.Drawing.Font('Segoe UI', 9)
$form.KeyPreview = $true

$tabs = New-Object System.Windows.Forms.TabControl
$tabs.Dock = 'Fill'
$form.Controls.Add($tabs)

# Shared helper for consistent positioning.
function New-Label($text,$x,$y,$w,$h=22) { $c=New-Object System.Windows.Forms.Label; $c.Text=$text; $c.Location=New-Object System.Drawing.Point($x,$y); $c.Size=New-Object System.Drawing.Size($w,$h); return $c }
function New-Button($text,$x,$y,$w,$h=30) { $c=New-Object System.Windows.Forms.Button; $c.Text=$text; $c.Location=New-Object System.Drawing.Point($x,$y); $c.Size=New-Object System.Drawing.Size($w,$h); return $c }
function New-TextBox($x,$y,$w,$h,[bool]$multi=$false,[bool]$readOnly=$false) { $c=New-Object System.Windows.Forms.TextBox; $c.Location=New-Object System.Drawing.Point($x,$y); $c.Size=New-Object System.Drawing.Size($w,$h); $c.Multiline=$multi; $c.ReadOnly=$readOnly; if($multi){$c.ScrollBars='Vertical';$c.AcceptsReturn=$true}; return $c }

# PROJECT TAB
$tabProject = New-Object System.Windows.Forms.TabPage
$tabProject.Text = "Project & Task"
$tabs.TabPages.Add($tabProject) | Out-Null
$tabProject.Controls.Add((New-Label 'Local project root' 16 14 130))
$txtProject = New-TextBox 150 10 830 26
$btnBrowse = New-Button 'Browse...' 990 8 100
$btnOpenProject = New-Button 'Open / Initialize' 1100 8 110
$tabProject.Controls.AddRange(@($txtProject,$btnBrowse,$btnOpenProject))
$tabProject.Controls.Add((New-Label 'GitHub repo / folder URL' 16 50 150))
$txtGitHubUrl = New-TextBox 166 46 620 26
# Windows PowerShell 5.1 uses .NET Framework WinForms, which has no PlaceholderText property.
# Provide the URL hint through a native ToolTip instead of setting a newer WinForms property.
$tipGitHubUrl = New-Object System.Windows.Forms.ToolTip
$tipGitHubUrl.AutoPopDelay = 12000
$tipGitHubUrl.InitialDelay = 500
$tipGitHubUrl.ReshowDelay = 100
$tipGitHubUrl.ShowAlways = $true
$tipGitHubUrl.SetToolTip($txtGitHubUrl, 'Enter a repository URL or a folder URL such as https://github.com/owner/repository/tree/main/src/project')
$txtGitHubUrl.AccessibleDescription = 'GitHub repository URL or folder URL. Folder format: https://github.com/owner/repository/tree/branch/path/to/folder'
$tabProject.Controls.Add($txtGitHubUrl)
$tabProject.Controls.Add((New-Label 'Branch override' 800 50 110))
$txtGitHubBranch = New-TextBox 910 46 150 26
$btnImportGitHub = New-Button 'Import GitHub' 1070 44 140
$tabProject.Controls.AddRange(@($txtGitHubBranch,$btnImportGitHub))
$btnExplorer = New-Button 'Open project folder' 16 82 170
$btnOpenState = New-Button 'Edit shared state' 196 82 150
$lblProjectStatus = New-Label 'No project selected.' 365 86 835 24
$tabProject.Controls.AddRange(@($btnExplorer,$btnOpenState,$lblProjectStatus))
$tabProject.Controls.Add((New-Label 'What do you want the swarm to do? Describe the desired result in plain language — no technical formatting needed.' 16 118 1150))
$txtTask = New-TextBox 16 142 1190 76 $true
$tabProject.Controls.Add($txtTask)
$tipTask = New-Object System.Windows.Forms.ToolTip
$tipTask.AutoPopDelay = 15000
$tipTask.InitialDelay = 400
$tipTask.ReshowDelay = 100
$tipTask.SetToolTip($txtTask, 'Examples: I want an optimization pass. | Make the effects more photorealistic. | Investigate the camera tracking delay. The harness supplies the planning, delegation, file-selection and output-format rules automatically.')
$tabProject.Controls.Add((New-Label 'Optional extra guidance (advanced; leave blank and let the Lead decide)' 16 224 950))
$txtWorkerInstruction = New-TextBox 16 248 1190 54 $true
$tabProject.Controls.Add($txtWorkerInstruction)
$tabProject.Controls.Add((New-Label 'Optional starter context files (advanced; the Lead can select specialist files for each worker)' 16 308 930))
$txtContextFiles = New-TextBox 16 332 900 76 $true
$btnBrowseContext = New-Button 'Add context file...' 930 332 170 32
$btnOpenShared = New-Button 'Open shared state folder' 930 374 170 32
$tabProject.Controls.AddRange(@($txtContextFiles,$btnBrowseContext,$btnOpenShared))
$tabProject.Controls.Add((New-Label 'Max workers' 16 424 90))
$numWorkers = New-Object System.Windows.Forms.NumericUpDown
$numWorkers.Location = New-Object System.Drawing.Point(110,420)
$numWorkers.Size = New-Object System.Drawing.Size(65,26)
$numWorkers.Minimum = 1
$numWorkers.Maximum = $script:MaxWorkers
$numWorkers.Value = 3
$tabProject.Controls.Add($numWorkers)
$chkIncludeState = New-Object System.Windows.Forms.CheckBox
$chkIncludeState.Text = 'Include shared state'
$chkIncludeState.Checked = $true
$chkIncludeState.Location = New-Object System.Drawing.Point(200,421)
$chkIncludeState.AutoSize = $true
$tabProject.Controls.Add($chkIncludeState)
$chkLeadThink = New-Object System.Windows.Forms.CheckBox
$chkLeadThink.Text = 'Lead initial Think'
$chkLeadThink.Checked = $true
$chkLeadThink.Location = New-Object System.Drawing.Point(360,421)
$chkLeadThink.AutoSize = $true
$tabProject.Controls.Add($chkLeadThink)
$chkLeadControlsContext = New-Object System.Windows.Forms.CheckBox
$chkLeadControlsContext.Text = 'Let Lead choose worker context files + individual instructions'
$chkLeadControlsContext.Checked = $true
$chkLeadControlsContext.Location = New-Object System.Drawing.Point(510,421)
$chkLeadControlsContext.AutoSize = $true
$tabProject.Controls.Add($chkLeadControlsContext)
$tabProject.Controls.Add((New-Label 'Local folders do not need Git for research. GitHub import clones locally using your Git credentials; AI receives no GitHub access. Export the result as a ZIP.' 16 462 1180 24))
$tabProject.Controls.Add((New-Label 'Workflow: choose local folder or import GitHub → start Lead → import Lead plan → launch workers → import responses → merge/review/apply → export ZIP.' 16 490 1180 44))

# AGENTS TAB
$tabAgents = New-Object System.Windows.Forms.TabPage
$tabAgents.Text = "Agents & Windows"
$tabs.TabPages.Add($tabAgents) | Out-Null
$tabAgents.Controls.Add((New-Label 'Selected agent role' 16 18 125))
$cmbRole = New-Object System.Windows.Forms.ComboBox
$cmbRole.Location = New-Object System.Drawing.Point(145,14)
$cmbRole.Size = New-Object System.Drawing.Size(180,26)
$cmbRole.DropDownStyle = 'DropDownList'
[void]$cmbRole.Items.AddRange([string[]]$script:Roles)
$cmbRole.SelectedIndex = 0
$tabAgents.Controls.Add($cmbRole)
$btnRefreshWindows = New-Button 'Refresh visible windows' 345 12 190
$btnStartTemporaryLead = New-Button 'Start new swarm (Lead)' 545 12 195
$btnLaunchPlan = New-Button 'Create workers + Merge' 750 12 220
$btnLaunchPlan.Enabled = $false
$btnAutoSetup = New-Button 'Use existing chats + tile' 980 12 220
$tabAgents.Controls.AddRange(@($btnRefreshWindows,$btnStartTemporaryLead,$btnLaunchPlan,$btnAutoSetup))
$tabAgents.Controls.Add((New-Label 'Start new swarm opens one fresh Firefox Temporary Chat for the Lead and sends the planning prompt. Import the Lead response to create exactly its requested worker chats plus one Merge Manager, apply per-message Think choices, and tile the dashboard.' 16 52 1185 42))
$lblLeadPlanStatus = New-Label 'Lead plan: not started.' 16 258 1185 20
$lblLeadPlanStatus.ForeColor = [System.Drawing.Color]::DarkSlateBlue
$tabAgents.Controls.Add($lblLeadPlanStatus)
$cmbWindows = New-Object System.Windows.Forms.ComboBox
$cmbWindows.Location = New-Object System.Drawing.Point(16,98)
$cmbWindows.Size = New-Object System.Drawing.Size(1185,28)
$cmbWindows.DropDownStyle = 'DropDownList'
$tabAgents.Controls.Add($cmbWindows)
$btnRegister = New-Button 'Register selected window' 16 134 190
$btnUnregister = New-Button 'Unregister role' 216 134 140
$btnActivate = New-Button 'Activate selected chat' 366 134 170
$btnPaste = New-Button 'Paste current prompt' 546 134 160
$btnSubmit = New-Button 'Send Enter (submit)' 716 134 160
$btnCopyPrompt = New-Button 'Copy prompt only' 886 134 160
$btnFocusComposer = New-Button 'Test textbox focus' 1056 134 145
$tabAgents.Controls.AddRange(@($btnRegister,$btnUnregister,$btnActivate,$btnPaste,$btnSubmit,$btnCopyPrompt,$btnFocusComposer))

# ChatGPT composer focus uses Windows UI Automation. It locates the actual
# accessible message textbox and focuses it without mouse clicks or coordinates.
$grpComposer = New-Object System.Windows.Forms.GroupBox
$grpComposer.Text = 'Keyboard-only ChatGPT input'
$grpComposer.Location = New-Object System.Drawing.Point(16,172)
$grpComposer.Size = New-Object System.Drawing.Size(1185,82)
$grpComposer.Controls.Add((New-Label 'Browser activation uses SetForegroundWindow; composer focus uses Windows UI Automation; paste and submit use Ctrl+V / Enter. No mouse movement or coordinate targeting.' 14 25 1150 42))
$tabAgents.Controls.Add($grpComposer)

$tabAgents.Controls.Add((New-Label 'Registered chat windows' 16 284 260))
$lstRegistered = New-Object System.Windows.Forms.ListBox
$lstRegistered.Location = New-Object System.Drawing.Point(16,308)
$lstRegistered.Size = New-Object System.Drawing.Size(1185,78)
$tabAgents.Controls.Add($lstRegistered)
$btnBuildLead = New-Button 'Build Lead prompt' 16 394 155
$btnBuildWorker = New-Button 'Build Worker prompt' 181 394 165
$btnBuildMerge = New-Button 'Build Merge prompt' 356 394 160
$btnPreview = New-Button 'Preview / refresh' 526 394 140
$btnImport = New-Button 'Import copied response' 676 394 190
$btnBuildFileAddendum = New-Button 'Build requested files' 876 394 190
$tabAgents.Controls.AddRange(@($btnBuildLead,$btnBuildWorker,$btnBuildMerge,$btnPreview,$btnImport,$btnBuildFileAddendum))
$tabAgents.Controls.Add((New-Label 'Current prompt preview' 16 438 300))
$rtbPrompt = New-Object System.Windows.Forms.RichTextBox
$rtbPrompt.Location = New-Object System.Drawing.Point(16,462)
$rtbPrompt.Size = New-Object System.Drawing.Size(1185,342)
$rtbPrompt.Anchor = 'Top,Bottom,Left,Right'
$rtbPrompt.ReadOnly = $true
$rtbPrompt.WordWrap = $true
$tabAgents.Controls.Add($rtbPrompt)
$lblPromptLength = New-Label 'Prompt: 0 characters' 16 812 300
$tabAgents.Controls.Add($lblPromptLength)

# INBOX / MERGE TAB
$tabMerge = New-Object System.Windows.Forms.TabPage
$tabMerge.Text = "Inbox & Merge"
$tabs.TabPages.Add($tabMerge) | Out-Null
$tabMerge.Controls.Add((New-Label 'Imported responses (select an item to view its stored text)' 16 16 700))
$lstInbox = New-Object System.Windows.Forms.ListBox
$lstInbox.Location = New-Object System.Drawing.Point(16,42)
$lstInbox.Size = New-Object System.Drawing.Size(380,300)
$tabMerge.Controls.Add($lstInbox)
$rtbImported = New-Object System.Windows.Forms.RichTextBox
$rtbImported.Location = New-Object System.Drawing.Point(412,42)
$rtbImported.Size = New-Object System.Drawing.Size(790,300)
$rtbImported.ReadOnly = $true
$rtbImported.WordWrap = $true
$rtbImported.Anchor = 'Top,Left,Right'
$tabMerge.Controls.Add($rtbImported)
$btnImportAgain = New-Button 'Import clipboard for selected role' 16 356 235
$btnBuildMerge2 = New-Button 'Build Merge Manager prompt' 261 356 230
$btnValidate = New-Button 'Validate merge patch' 501 356 190
$btnApply = New-Button 'Apply merge patch' 701 356 170
$tabMerge.Controls.AddRange(@($btnImportAgain,$btnBuildMerge2,$btnValidate,$btnApply))
$tabMerge.Controls.Add((New-Label 'Extracted Merge Manager patch (review before validating/applying)' 16 404 700))
$rtbPatch = New-Object System.Windows.Forms.RichTextBox
$rtbPatch.Location = New-Object System.Drawing.Point(16,430)
$rtbPatch.Size = New-Object System.Drawing.Size(1185,350)
$rtbPatch.Anchor = 'Top,Bottom,Left,Right'
$rtbPatch.ReadOnly = $true
$rtbPatch.WordWrap = $false
$tabMerge.Controls.Add($rtbPatch)

# GIT / LOG TAB
$tabGit = New-Object System.Windows.Forms.TabPage
$tabGit.Text = "Git & Activity"
$tabs.TabPages.Add($tabGit) | Out-Null
$btnGitStatus = New-Button 'Git status' 16 16 130
$btnGitPull = New-Button 'Git pull' 156 16 130
$btnGitPush = New-Button 'Git push' 296 16 130
$btnGitPull.Enabled = $false
$btnGitPush.Enabled = $false
$btnOpenInbox = New-Button 'Open local swarm data' 436 16 190
$btnExportZip = New-Button 'Export project ZIP' 636 16 170
$tabGit.Controls.AddRange(@($btnGitStatus,$btnGitPull,$btnGitPush,$btnOpenInbox,$btnExportZip))
$tabGit.Controls.Add((New-Label 'Git output / patch validation results' 16 60 500))
$rtbGitOutput = New-Object System.Windows.Forms.RichTextBox
$rtbGitOutput.Location = New-Object System.Drawing.Point(16,84)
$rtbGitOutput.Size = New-Object System.Drawing.Size(1185,190)
$rtbGitOutput.ReadOnly = $true
$rtbGitOutput.WordWrap = $false
$tabGit.Controls.Add($rtbGitOutput)
$tabGit.Controls.Add((New-Label 'Activity log' 16 292 300))
$script:LogList = New-Object System.Windows.Forms.ListBox
$script:LogList.Location = New-Object System.Drawing.Point(16,316)
$script:LogList.Size = New-Object System.Drawing.Size(1185,480)
$script:LogList.Anchor = 'Top,Bottom,Left,Right'
$tabGit.Controls.Add($script:LogList)

# Event handlers - errors are shown in one place.
$runUi = { param($Action) try { & $Action } catch { Show-ErrorMessage $_.Exception.Message; Add-Log "ERROR: $($_.Exception.Message)" } }
$btnBrowse.Add_Click({ $dlg=New-Object System.Windows.Forms.FolderBrowserDialog; $dlg.Description='Select the local project root'; if($script:ProjectRoot){$dlg.SelectedPath=$script:ProjectRoot}; if($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK){$txtProject.Text=$dlg.SelectedPath} })
$btnOpenProject.Add_Click({ & $runUi { Initialize-Project -Path $txtProject.Text -SourceType Local } })
$btnImportGitHub.Add_Click({ & $runUi { Import-GitHubProject } })
$btnExportZip.Add_Click({ & $runUi { Export-ProjectZip } })
$btnExplorer.Add_Click({ & $runUi { Open-ProjectFolder } })
$btnOpenState.Add_Click({ & $runUi { Open-StateFile } })
$btnOpenShared.Add_Click({ & $runUi { Ensure-Project; Start-Process explorer.exe -ArgumentList @("`"$script:SharedRoot`"") } })
$btnBrowseContext.Add_Click({
    & $runUi {
        Ensure-Project
        $dlg=New-Object System.Windows.Forms.OpenFileDialog
        $dlg.Title='Select a source file under the project root'
        $dlg.InitialDirectory=$script:ProjectRoot
        $dlg.Multiselect=$true
        if($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK){
            $current=@($txtContextFiles.Text -split "`r?`n" | Where-Object { $_ })
            foreach($file in $dlg.FileNames){
                $full=[IO.Path]::GetFullPath($file); $prefix=$script:ProjectRoot.TrimEnd('\')+'\'
                if(-not $full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){ throw "Selected file is outside project root: $file" }
                $rel=$full.Substring($prefix.Length)
                if($current -notcontains $rel){$current += $rel}
            }
            $txtContextFiles.Text=$current -join "`r`n"
        }
    }
})
$btnRefreshWindows.Add_Click({ & $runUi { Refresh-WindowList } })
$btnStartTemporaryLead.Add_Click({ & $runUi { Start-TemporaryLead } })
$btnLaunchPlan.Add_Click({ & $runUi { Launch-AgentsFromLeadPlan } })
$btnAutoSetup.Add_Click({ & $runUi { Auto-SetupChatGPTWindows } })
$btnRegister.Add_Click({ & $runUi { Register-SelectedWindow } })
$btnUnregister.Add_Click({ & $runUi { Unregister-SelectedWindow } })
$btnActivate.Add_Click({ & $runUi { Activate-SelectedWindow } })
$btnPaste.Add_Click({ & $runUi { Paste-PromptToWindow } })
$btnFocusComposer.Add_Click({ & $runUi { Test-FocusSelectedComposer } })
$btnSubmit.Add_Click({ & $runUi { Submit-EnterToWindow } })
$btnCopyPrompt.Add_Click({ & $runUi { Copy-CurrentPrompt } })
$btnBuildLead.Add_Click({ & $runUi { Build-LeadPrompt } })
$btnBuildWorker.Add_Click({ & $runUi { Build-WorkerPrompt } })
$btnBuildFileAddendum.Add_Click({ & $runUi { Build-WorkerContextAddendum } })
$btnBuildMerge.Add_Click({ & $runUi { Build-MergePrompt } })
$btnPreview.Add_Click({ $rtbPrompt.Text=$script:CurrentPrompt })
$btnImport.Add_Click({ & $runUi { Import-ClipboardResponse } })
$btnImportAgain.Add_Click({ & $runUi { Import-ClipboardResponse } })
$btnBuildMerge2.Add_Click({ & $runUi { Build-MergePrompt; $tabs.SelectedTab=$tabAgents } })
$btnValidate.Add_Click({ & $runUi { Validate-MergePatch } })
$btnApply.Add_Click({ & $runUi { Apply-MergePatch } })
$btnGitStatus.Add_Click({ & $runUi { Refresh-GitStatus } })
$btnGitPull.Add_Click({ & $runUi { Start-GitOperation -Operation pull } })
$btnGitPush.Add_Click({ & $runUi { Start-GitOperation -Operation push } })
$btnOpenInbox.Add_Click({ & $runUi { Ensure-Project; Start-Process explorer.exe -ArgumentList @("`"$script:DataRoot`"") } })
$lstInbox.Add_SelectedIndexChanged({
    if ($lstInbox.SelectedIndex -ge 0) {
        $entry = [string]$lstInbox.SelectedItem
        $parts = [Regex]::Split($entry, '\|', 2)
        if ($parts.Count -lt 2) { return }
        $leaf = $parts[1].Trim()
        $file = Join-Path $script:InboxRoot $leaf
        if (Test-Path -LiteralPath $file) { $rtbImported.Text=Get-Content -LiteralPath $file -Raw -Encoding UTF8 }
    }
})

# In-app shortcuts (only active while this harness window has focus; no global keyboard hook).
$form.Add_KeyDown({
    param($sender,$e)
    if ($e.Control -and $e.Shift -and $e.KeyCode -eq [System.Windows.Forms.Keys]::L) { & $runUi { Build-LeadPrompt }; $e.Handled=$true }
    elseif ($e.Control -and $e.Shift -and $e.KeyCode -eq [System.Windows.Forms.Keys]::W) { & $runUi { Build-WorkerPrompt }; $e.Handled=$true }
    elseif ($e.Control -and $e.Shift -and $e.KeyCode -eq [System.Windows.Forms.Keys]::M) { & $runUi { Build-MergePrompt }; $e.Handled=$true }
    elseif ($e.Control -and $e.Shift -and $e.KeyCode -eq [System.Windows.Forms.Keys]::I) { & $runUi { Import-ClipboardResponse }; $e.Handled=$true }
    elseif ($e.Control -and $e.Shift -and $e.KeyCode -eq [System.Windows.Forms.Keys]::P) { & $runUi { Paste-PromptToWindow }; $e.Handled=$true }
})

Update-RegisteredList
Add-Log 'LocalChat Swarm v0.4.4 ready. One pinned local clone is created per agent; enter a plain-language goal to start.'
Add-Log 'Temporary-chat setup uses Firefox --new-window and the Temporary Chat URL; prompt text is pasted only after UIA composer focus. Responses remain explicit user clipboard imports.'
$form.Add_Shown({ $form.Activate() })
[void]$form.ShowDialog()
