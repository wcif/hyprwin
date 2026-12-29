-- Launch with hyprwin.exe --config examples/desktop.lua
-- Uses the Windows animation preference. Pause with Ctrl+Alt+Shift+P, quit with Ctrl+Alt+Shift+Q.
config = {
    modkey = "SUPER",
    layout = "dwindle",
    gaps_in = 4,
    gaps_out = 8,
    smart_gaps = true,
    border_size = 2,
    active_border = { "#89DCEB", "#B4BEFE", angle = 35 },
    inactive_border = "#3C4257",
    mouse_binds = true,
    mouse_wheel_workspaces = true,
    drag_threshold = 4,
    drag_split = true,
    drop_preview = true,
    snap_distance = 10,
    focus_follows_mouse = true,
    cursor_warping = false,
}

animation("open", { duration = 145, scale = 0.965 })
animation("windows", { duration = 195, curve = "easeOutQuint" })
animation("fade", { duration = 125 })
animation("workspaces", { duration = 165, style = "slide" })

bar = {
    height = 32, font = "Segoe UI", font_size = 13,
    background = "#171B26", foreground = "#D9E1F2", accent = "#89DCEB", opacity = 0.97,
    left = { "workspaces" },
    center = { "tabs", "title" },
    right = {
        { "layout", on_click = function() dispatch("layout", "toggle") end },
        "battery", { "clock", format = "ddd  d MMM   HH:mm" },
    },
}

for index, name in ipairs({ "dwindle", "master", "grid", "columns", "rows", "monocle" }) do
    bind("SUPER ALT", "F" .. index, "layout", name)
end
bind("SUPER ALT", "PAGEUP", "focusmonitor", "left")
bind("SUPER ALT", "PAGEDOWN", "focusmonitor", "right")
bind("SUPER ALT SHIFT", "PAGEUP", "movetomonitor", "left")
bind("SUPER ALT SHIFT", "PAGEDOWN", "movetomonitor", "right")
bind("SUPER SHIFT", ",", "workspace", "prevoccupied")
bind("SUPER SHIFT", ".", "workspace", "nextoccupied")
bind("SUPER ALT", "O", "workspace", "empty")
bind("SUPER ALT", "F", "cycle", "last")

-- Let Remote Desktop handle its own shortcuts while focused.
windowrule("passthrough", "mstsc.exe")
windowrule("noanimation", "mstsc.exe")
windowrule("nohover", "Taskmgr.exe")
