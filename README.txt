Experimental Aria Bolus Export — correspondence-preserving smoothing v3

Start with HYBRID_SDF_VCF.md, MESH_REFINEMENT.md and CORRESPONDENCE_MODES.md.
The supplied XML selects SDF_VCF_HYBRID for evaluation. SDF_DEFORMATION and
VOLUME_CONSTRAINED_TAUBIN remain selectable. All three preserve connectivity
after geometry-preserving preparation and enforce fixed reference-vertex
displacement and mesh volume.
NONE, LAPLACIAN, TAUBIN, and the December 9 SDF reconstruction modes remain
available. The older SDF_Developer_Manual.md and PERFORMANCE_UPDATE.md describe
that reconstruction branch. Today's unsuccessful local reconstruction correction
systems are removed from this clean project.

Restore geometry3Sharp 1.0.324, verify ESAPI reference paths, build Release x64,
and deploy the updated XML alongside the DLL. Verify export_path. Preserve
baseline files and use separate output folders; exports can overwrite files.
Non-clinical experimental use only. No Windows/ESAPI build or clinical
validation was performed. See the guide for mathematical limitations and tests.
