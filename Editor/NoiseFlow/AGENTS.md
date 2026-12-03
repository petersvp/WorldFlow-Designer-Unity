# NoiseFlow graph editor rules

- Dropdowns drawn inside Noise Graph node bodies must use graph-aware popup positioning. Draw the button with `EditorGUI.DropdownButton`, capture `NodeGraphView.MouseScreenPosition`, populate a `GenericMenu`, and open it through `NodeGraphView.QueuePopupAtScreenPosition`. The graph host opens the menu on repaint after restoring its GUI transform. Do not use `EditorGUI.Popup` or show a menu directly from graph-local coordinates for these dropdowns.
