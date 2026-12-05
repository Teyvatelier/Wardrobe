Create a Wardrobe translation

1. Open Language… in the main Wardrobe window and choose Save English template….
   You can also copy en.json from the folder containing SkinSwitchNative.exe.
2. Give the copy a name such as fr.json. Translate the text on the right of each
   key. Keep the keys on the left, numbered placeholders such as {0} and {1:0.##},
   and JSON escapes such as \n. Placeholders can move to suit the sentence.
   Save the file as UTF-8 JSON.
3. Choose Language… → Load translation… and open your file. The window reopens
   in your language. Wardrobe keeps a copy of the translation for future launches.
   After editing the file, use Load translation… again to pick up the changes.

Example prompt for Codex

Translate the values in en.json into my language and save a new UTF-8 JSON file.
Keep every key, placeholder and line break. Use short, natural labels for buttons.

Missing entries use the English text. When Wardrobe gains new features, export
a fresh template and add the new keys to your translation. Use English restores
the default language. The included uk.json is a complete Ukrainian translation.

Import reports use the selected language, including reports for outfits already
in your wardrobe. Resource names and file paths remain exactly as recorded.

This file controls the Windows app. Outfit names, switch labels and option names
come from the outfit author. The Blender add-on has its own English Wardrobe panel.
