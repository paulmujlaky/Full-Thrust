# Landmass sources

The `.landmass` files are cube-face grids made by `tools/FullThrust.Landmass`, the Earth's heavily smoothed, and the `.patch` files finer grids over single places. The Earth's climate comes from its landmass, and the Moon's maria from its own.

- Earth (`earth.landmass`): NOAA National Centers for Environmental Information, ETOPO 2022 15 Arc-Second Global Relief Model, doi:10.25921/fd45-gt74. U.S. Government work, public domain. [Source](https://www.ncei.noaa.gov/products/etopo-global-relief-model)
- Moon (`moon.landmass`): heights from NASA's CGI Moon Kit (`ldem_64_uint.tif`), made from the Lunar Reconnaissance Orbiter's Lunar Orbiter Laser Altimeter (LOLA), kept at 1.3 km; the maria are the dark ground of the same kit's colour map. NASA's Scientific Visualization Studio; NASA media, not under copyright. [Source](https://svs.gsfc.nasa.gov/4720)
- Sea of Tranquility (`moon-tranquility.patch`): 96 km at 60 m, from SLDEM2015 (Barker et al. 2016, doi:10.1016/j.icarus.2015.07.039), LOLA and SELENE Kaguya Terrain Camera teams, published by the LOLA team as open NASA data. [Source](https://imbrium.mit.edu/DATA/SLDEM2015/)
- Apollo 11 landing site (`moon-apollo-11.patch`): 4 by 8 km at 4 m, from the LROC Narrow Angle Camera stereo model NAC_DTM_APOLLO11 (Henriksen et al. 2016, doi:10.1016/j.icarus.2016.05.012), NASA/GSFC/Arizona State University, now credited as NASA/GSFC/Intuitive Machines. Taken from the LROC node of NASA's Planetary Data System, whose products are in the public domain ([terms](https://www.lroc.asu.edu/about/terms)). [Source](https://wms.lroc.im-ldi.com/lroc/view_rdr/NAC_DTM_APOLLO11)

`tools/fetch-moon.sh` downloads the Moon's sources and makes its files again.

## Measured ground

The `.relief` packs in `data/terrain`, which `tools/fetch-terrain.sh` makes, hold the ground itself. Only what is finer than they are is procedural.

- Land heights: Copernicus DEM GLO-90 and GLO-30. Produced using Copernicus WorldDEM © DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018, provided under COPERNICUS by the European Union and ESA; all rights reserved. [Source](https://registry.opendata.aws/copernicus-dem/)
- Land cover and shores: ESA WorldCover 10 m 2021 v200, © ESA WorldCover project 2021, contains modified Copernicus Sentinel data (2021) processed by the ESA WorldCover consortium, CC BY 4.0; doi:10.5281/zenodo.7254221. Resampled, and towns replaced by the ground round them. [Source](https://esa-worldcover.org/)
- Sea floor and the ground the others leave out: NOAA ETOPO 2022 60 Arc-Second Global Relief Model, doi:10.25921/fd45-gt74. Public domain. [Source](https://www.ncei.noaa.gov/products/etopo-global-relief-model)
- Regional colour: NASA Blue Marble Next Generation, July 2004, Reto Stöckli, NASA Earth Observatory; towns taken out. NASA media, not under copyright. [Source](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/)
- Ground round the launch sites: U.S. Geological Survey, 3D Elevation Program 1/3 arc-second. Public domain. [Source](https://www.usgs.gov/3d-elevation-program)
- The Moon up to sixty degrees: SLDEM2015, as above, at 128 pixels a degree; the poles: LOLA LDEM_128 (Smith et al. 2010, doi:10.1029/2010GL043751). Open NASA data. [Source](https://imbrium.mit.edu/DATA/)
