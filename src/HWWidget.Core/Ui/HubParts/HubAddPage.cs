using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HWWidgetNext.Models;
using HWWidgetNext.Services;

namespace HWWidgetNext.Ui;

public partial class ControlHub
{
    // ------------------------------------------------------------------ pagina "Aggiungi widget"

    private void BuildAddPage()
    {
        PageHeader("Aggiungi widget",
            "Crea un nuovo pannello: puoi averne quanti vuoi, ognuno con posizione, dimensioni e contenuto propri.");
        SubTitle("Scegli il widget da creare");

        // Stessa lista del tray e del menu del widget: i preset non possono divergere.
        foreach (var preset in WidgetPresets.All)
        {
            var capture = preset;
            string idKey = capture.Key ?? "all";
            string label = Loc.T(capture.Label);
            var button = TextButton("Crea", () => AddPreset(capture.Key),
                accent: capture.Key is null or "ds",
                automationId: "create-" + idKey,
                automationName: Loc.T("Crea") + " " + label);
            button.ToolTip = Loc.T(capture.Description);
            button.VerticalAlignment = VerticalAlignment.Center;
            _page.Children.Add(Card(capture.Glyph, capture.Label, capture.Description, button,
                automationId: "preset-" + idKey));
        }
    }

    private void AddPreset(string? presetKey)
    {
        if (_closed) return;
        int before = _app.Widgets.Count;
        string? newId = null;
        RunWidgetOperation(() =>
        {
            _app.NewWidget(presetKey);
            if (_app.Widgets.Count > before)
                newId = _app.Widgets[_app.Widgets.Count - 1].InstanceId;
        });
        if (newId == null) return; // limite raggiunto o errore: nessuna pagina da cambiare
        Rebuild(WidgetPrefix + newId);
    }
}
