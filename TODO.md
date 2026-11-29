# Night Mode Implementation Plan

## Phase 1: Core Theme System (DesktopStyle.cs)
- [ ] Add Theme enum (System, Light, Dark) to Config.cs
- [ ] Transform DesktopStyle into a theme-aware palette with Surface, PrimaryFill, PrimaryHover, PrimaryText, etc.
- [ ] Add status colors for Running, Paused, Done, Failed
- [ ] Add dark palette values
- [ ] Add light palette values
- [ ] Add theme switching logic with event notification

## Phase 2: Config Persistence (Config.cs)
- [ ] Add Theme property to Config class
- [ ] Default to System
- [ ] Ensure serialization works

## Phase 3: Native DWM Dark Title Bar (Native.cs)
- [ ] Add P/Invoke for DwmSetWindowAttribute
- [ ] Add DWMWA_USE_IMMERSIVE_DARK_MODE constant
- [ ] Add helper method to enable/disable dark title bar

## Phase 4: SettingsPage.cs - Theme Control
- [ ] Add Theme ComboBox to SettingsPage
- [ ] Add Theme setting to LoadFrom/ApplyTo
- [ ] Ensure live preview when changing theme in settings

## Phase 5: MainForm.cs - Theme Application
- [ ] Replace all hardcoded Color.White and SystemColors with theme tokens
- [ ] Apply theme to form, split panels, list view, status strip, log boxes
- [ ] Handle ListView headers, scrollbars with SetWindowTheme
- [ ] Add theme change event handler to re-theme all controls
- [ ] Apply dark title bar when Dark theme active

## Phase 6: JobDialog.cs - Theme Application
- [ ] Replace all hardcoded colors with theme tokens
- [ ] Apply theme to dialog forms, text boxes, combo boxes
- [ ] Apply dark title bar to dialogs

## Phase 7: System Theme Detection
- [ ] Read HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme
- [ ] React to UserPreferenceChanged message
- [ ] Update theme when System setting changes

## Phase 8: Build & Test
- [ ] Build the project
- [ ] Test Light theme
- [ ] Test Dark theme
- [ ] Test System theme (both light and dark Windows modes)
- [ ] Verify no hardcoded Color.White or SystemColors.WindowText remain
- [ ] Take screenshots of queue page, settings page, job dialog in each theme