# Cover and icon art

Scripts that make `game/icon.png`, `game/icon.ico`, `docs/media/cover.png` and `docs/media/social-preview.png`: the Earth (NASA imagery) with its continents under ice, in a ring of blue flame. They contain no original game assets.

1. Download NASA's public-domain Earth maps into `tools/art/dl/` (git-ignored):
   - `earth_day.jpg`: [Blue Marble Next Generation, December, topography and bathymetry, 5400×2700](https://eoimages.gsfc.nasa.gov/images/imagerecords/73000/73909/world.topo.bathy.200412.3x5400x2700.jpg)
   - `earth_night.jpg`: [Black Marble 2012, 3600×1800](https://eoimages.gsfc.nasa.gov/images/imagerecords/79000/79765/dnb_land_ocean_ice.2012.3600x1800.jpg)
2. Render the Earth with Blender 5.1 (Cycles, transparent background). `--ice` puts the continents under ice, like the campaign's first globe:

   ```sh
   blender --background --factory-startup --python scene.py -- --out earth_icon.png --w 1024 --h 1024 --samples 160 --layout icon --mask --ice
   blender --background --factory-startup --python scene.py -- --out earth_cover.png --w 2560 --h 1280 --samples 160 --layout cover --mask --ice
   ```

3. Paint the flames, and the stars for the cover. This step runs in Blender's own Python, which includes numpy:

   ```sh
   blender --background --factory-startup --python flames.py -- --in earth_icon.png --out icon_flames.png --layout icon
   blender --background --factory-startup --python flames.py -- --in earth_cover.png --out cover_base.png --layout cover --seed 23
   ```

4. Add the title to the cover. This needs Pillow and the Windows font Bahnschrift:

   ```sh
   python title.py cover_base.png cover.png
   ```

5. Crop the icon to its flames (the box around alpha > 40, 4 % margin) and save it as PNG (512 px) and ICO (16–256 px).
