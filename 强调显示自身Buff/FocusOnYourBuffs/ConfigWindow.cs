using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System;
using System.Numerics;

namespace FocusOnYourBuffs
{
    public sealed class ConfigWindow : Window
    {
        private readonly Configuration _config;

        public ConfigWindow(Configuration config)
            : base("强调显示自身Buff###FocusOnYourBuffsConfig")
        {
            _config = config;

            Size = new Vector2(420f, 190f);
            SizeCondition = ImGuiCond.FirstUseEver;
        }

        public override void Draw()
        {
            bool enabled = _config.Enabled;
            if (ImGui.Checkbox("启用插件", ref enabled))
            {
                _config.Enabled = enabled;
                _config.Save();
            }

            ImGui.Spacing();

            float scale = _config.Scale;
            if (ImGui.SliderFloat("自身Buff图标放大倍数", ref scale, 1.0f, 2.0f, "%.2f", ImGuiSliderFlags.None))
            {
                _config.Scale = Math.Clamp(scale, 1.0f, 2.0f);
                _config.Save();
            }

            if (ImGui.Button("恢复默认 1.50", new Vector2(120f, 0f)))
            {
                _config.Scale = 1.5f;
                _config.Save();
            }

            ImGui.Spacing();
            ImGui.TextUnformatted("作用对象：状态效果 - 强化状态（HUD 上的自身 Buff 栏）");
            ImGui.TextUnformatted("自身赋予的 Buff 会排在最前面，其余 Buff 保持原有顺序。");
            ImGui.TextUnformatted("命令：/foyb dump 输出调试信息，/foyb reset 重置布局缓存。");
        }
    }
}
