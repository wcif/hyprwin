-- HyprWin configuration. Saved changes are applied immediately.
-- Every setting and command is described in docs/CONFIG.md of https://github.com/wcif/hyprwin

config = {
    modkey = "SUPER", -- the key used by the built-in shortcuts

    gaps_in = 5,
    gaps_out = 10,
    smart_gaps = false, -- no gaps or border when there is only one window

    layout = "dwindle", -- also master, grid, rows, columns or monocle
    workspaces = 10,

    default_binds = true, -- false keeps only explicit keyboard binds and the emergency shortcuts
    mouse_binds = true, -- modkey + left drag moves, right drag resizes
    mouse_wheel_workspaces = true, -- modkey + wheel over a managed window
    drag_threshold = 4,
    drag_split = true, -- drop at the edge of a dwindle tile to split, in the middle to swap
    drop_preview = true, -- outline the destination during a modifier drag
    snap_distance = 10, -- use 0 to disable floating snap
    focus_follows_mouse = true,
    cursor_follows_focus = true, -- center the pointer after keyboard focus, moves and workspace changes
    bypass_size_limits = true, -- opt in to skipping native track limits on final tile placement
    float_on_minimum_size = false, -- keep the split even when a client refuses to shrink

    border_size = 2,
    active_border = "#89b4fa",
    inactive_border = "#45475a",
    -- active_border = { "#89b4fa", "#cba6f7", angle = 45 }, -- a gradient

    -- active_opacity = 1.0,
    -- inactive_opacity = 0.9,

    -- animations = false, -- without this, the "Animation effects" switch of Windows decides
    animation_speed = 1.0,
    animations = true, animation_backend = "ghost", -- "ghost" uses live thumbnails when available
}

-- animation("open", { duration = 300, scale = 0.87 })
-- animation("windows", { duration = 300 })
-- animation("windows", { damping = "underdamped" }) -- opt in to the original bounce
-- animation("windows", { duration = 250, curve = "easeOutQuint" })
-- animation("borderangle", { enabled = true }) -- turns the border gradient

-- A status bar. Remove the dashes to turn it on.
-- bar = {
--     left = { "workspaces" },
--     center = { "tabs", "title" },
--     right = { "cpu", "memory", "battery", { "clock", format = "ddd d MMM  HH:mm" } },
-- }

-- The built-in shortcuts are listed in CONFIG.md. bind() adds to them or replaces them, unbind() removes one.
-- bind("SUPER", "B", "exec", "https://duckduckgo.com")
-- bind("SUPER", "N", function() exec("notepad.exe") end)
-- bind("SUPER CTRL", "G", "layout", "grid")
-- bind("SUPER CTRL", "RIGHT", "focusmonitor", "right")
-- bind("SUPER CTRL", "DOWN", "preselect", "down")
-- unbind("SUPER", "V")

-- "float", "tile" or "ignore"
windowrule("float", "CalculatorApp.exe")
windowrule("float", "Taskmgr.exe")
-- windowrule("workspace", "Spotify.exe", 9)
-- windowrule("passthrough", "mstsc.exe") -- keep normal input in Remote Desktop
-- windowrule("pin", "CalculatorApp.exe")
-- windowrule("pseudo", "notepad.exe")
-- windowrule("float", { process = "chrome.exe", title = "Picture in picture" })

-- workspacerule(3, { layout = "master", gaps_in = 0 })

-- on("start", function() exec("wt.exe") end)

animation("windows", { damping = "critical" })
animation("open", { damping = "critical" })
animation("workspaces", { style = "slide" })
