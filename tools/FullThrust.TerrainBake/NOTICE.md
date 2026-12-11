The baked terrain packs in `data/terrain` are derived from the following data sets. The bake tool downloads them; none are stored in the repository.

Earth

- Elevation and bathymetry: NOAA National Centers for Environmental Information, ETOPO 2022 15 Arc-Second Global Relief Model, doi:10.25921/fd45-gt74. U.S. Government work, public domain. [Source](https://www.ncei.noaa.gov/products/etopo-global-relief-model)
- Surface colour: NASA Earth Observatory, Blue Marble Next Generation, June 2004 base imagery (Reto Stöckli, NASA Goddard Space Flight Center). NASA imagery, no copyright; credit NASA Earth Observatory. [Source](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/)
- Land cover: Buchhorn, M. et al., Copernicus Global Land Service: Land Cover 100m, collection 3, epoch 2019, globe (v3.0.1), doi:10.5281/zenodo.3939050. Licensed CC BY 4.0. [Source](https://zenodo.org/records/3939050)
- Launch site elevation: U.S. Geological Survey, 3D Elevation Program 1/3 arc-second DEM, tile n29w081. Public domain. [Source](https://www.usgs.gov/3d-elevation-program)
- Launch site land cover: © ESA WorldCover project 2021 / Contains modified Copernicus Sentinel data (2021) processed by ESA WorldCover consortium. Zanaga, D. et al., ESA WorldCover 10 m 2021 v200, doi:10.5281/zenodo.7254221. Licensed CC BY 4.0. [Source](https://esa-worldcover.org)
- Streamed surface colour near the ground (not baked; fetched at run time and cached under `cache/imagery`): Sentinel-2 cloudless - https://s2maps.eu by EOX IT Services GmbH (Contains modified Copernicus Sentinel data 2016). Licensed CC BY 4.0. [Source](https://s2maps.eu)

Moon

- Elevation: NASA Lunar Reconnaissance Orbiter, Lunar Orbiter Laser Altimeter gridded data record LDEM_128 (Smith et al.), NASA Planetary Data System. Public domain. [Source](https://imbrium.mit.edu/DATA/LOLA_GDR/)
- Surface brightness: USGS Astrogeology Science Center, Lunar Clementine UVVIS 750 nm Global Mosaic 118 m v2. Public domain. [Source](https://astrogeology.usgs.gov/search/map/moon_clementine_uvvis_750nm_global_mosaic_118m)

Both CC BY 4.0 sets were resampled, reclassified into Full-Thrust's land cover classes and blended with the other sources.
