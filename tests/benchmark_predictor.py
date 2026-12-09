#!/usr/bin/env python3
"""Educational numerical analogue; no ESAPI, no g3. Not a C# timing benchmark.
Uses the same synthetic fixture from the SDF visual atlas and the C# predictor
quadrature and Newton equations. Mesh fallback is simplified (no mesh repair).
"""
import csv
from pathlib import Path
import numpy as np
from scipy.ndimage import map_coordinates
from skimage.measure import marching_cubes

ROOT = Path(__file__).resolve().parent
OFFSET, TOL = .5, .001

class FieldEstimator:
    def __init__(self, psi, h, eps_voxels, r):
        self.eps = h * eps_voxels
        self.weight = (h/r)**3
        lower, upper = -OFFSET-self.eps, OFFSET+self.eps
        for axis in range(3):
            assert np.take(psi, [0, -1], axis=axis).min() >= upper
        # Vectorized equivalent of trilinear subcell midpoint samples. C# skips
        # saturated cells during construction; this reference samples all cells.
        coords = np.meshgrid(*[(np.arange((n-1)*r)+.5)/r for n in psi.shape],indexing='ij')
        q = map_coordinates(psi.astype(float), coords, order=1).ravel()
        self.full = int(np.count_nonzero(q<=lower))
        self.band = q[(q>lower)&(q<upper)].astype(np.float32).astype(float)
        self.q = q
        self.evals = 0
    def evaluate(self,c):
        self.evals+=1
        t=np.clip((c-self.band)/self.eps,-1,1)
        return self.weight*(self.full+np.sum(.5+t*(.75-.25*t*t))), self.weight/self.eps*np.sum(.75*(1-t*t))
    def predict(self,target,tol=min(TOL,.0001),max_iterations=12):
        c=0.; v,slope=self.evaluate(c)
        if abs(v-target)/target<=tol: return c,v
        lo,hi=-OFFSET,OFFSET
        if v<target:
            lo=0.
            if self.evaluate(hi)[0]<=target: return None
        else:
            hi=0.
            if self.evaluate(lo)[0]>=target: return None
        for i in range(max_iterations):
            nxt=c+(target-v)/slope if slope>0 and i%3!=2 else np.nan
            guard=max(1e-12,(hi-lo)*1e-8)
            if not lo+guard<nxt<hi-guard: nxt=(lo+hi)/2
            if not lo<nxt<hi: break
            c=nxt; v,slope=self.evaluate(c)
            if abs(v-target)/target<=tol: return c,v
            if v<target: lo=c
            else: hi=c
        return None

def mesh_volume(v,f):
    edges=np.concatenate([f[:,[0,1]],f[:,[1,2]],f[:,[2,0]]])
    _,idx,n=np.unique(np.sort(edges,axis=1),axis=0,return_inverse=True,return_counts=True)
    balance=np.bincount(idx,weights=np.where(edges[:,0]<edges[:,1],1,-1))
    assert np.all(n==2) and np.all(balance==0)
    t=v[f]-v[0]
    assert np.all(np.linalg.norm(np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0]),axis=1)>1e-12)
    return abs(np.einsum('ij,ij->i',t[:,0],np.cross(t[:,1],t[:,2])).sum()/6)

def gradient(psi,points,h):
    xyz=points/h
    i=np.minimum(np.floor(xyz).astype(int),np.array(psi.shape)-2)
    u,v,w=(xyz-i).T; x,y,z=i.T
    a,b,c,d=psi[x,y,z],psi[x+1,y,z],psi[x,y+1,z],psi[x+1,y+1,z]
    e,f,g,k=psi[x,y,z+1],psi[x+1,y,z+1],psi[x,y+1,z+1],psi[x+1,y+1,z+1]
    lerp=lambda a,b,t:a+(b-a)*t
    return np.column_stack([lerp(lerp(b-a,d-c,v),lerp(f-e,k-g,v),w),lerp(lerp(c-a,d-b,u),lerp(g-e,k-f,u),w),lerp(lerp(e-a,f-b,u),lerp(g-c,k-d,u),v)])/h

def extract(psi,h,c):
    v,f,_,_=marching_cubes(psi,level=c,spacing=(h,)*3,allow_degenerate=False)
    v=v.astype(float)
    return v,f,mesh_volume(v,f)

def mesh_solve(psi,h,target,seed):
    c=seed; best=extract(psi,h,c); trace=[(c,best[2])]
    lo,hi=(c,OFFSET) if best[2]<target else (-OFFSET,c)
    vlo,vhi=(best[2],None) if best[2]<target else (None,best[2])
    for i in range(20):
        if abs(best[2]-target)/target<=TOL: break
        t=best[0][best[1]]; area=np.linalg.norm(np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0]),axis=1)/2
        mag=np.linalg.norm(gradient(psi,t.mean(1),h),axis=1)
        slope=np.sum(area/mag) if np.all(mag>=1e-6) else np.nan
        nxt=c+(target-best[2])/slope
        if not lo<nxt<hi:
            nxt=lo if vlo is None else hi if vhi is None else (lo+hi)/2
        cand=extract(psi,h,nxt); v=cand[2]; trace.append((nxt,v))
        if abs(v-target)<abs(best[2]-target): c,best=nxt,cand
        if abs(best[2]-target)/target<=TOL: break
        if (nxt==OFFSET and v<target) or (nxt==-OFFSET and v>target): raise RuntimeError('no mesh bracket')
        if v<target: lo,vlo=nxt,v
        else: hi,vhi=nxt,v
    assert abs(best[2]-target)/target<=TOL
    return c,best[2],trace

def main():
    a=np.load(ROOT/'synthetic_bolus_field.npz'); psi=a['psi']; h=float(a['h']); target=float(a['target_volume'])
    rows=[]
    for mode,r,eps in [('MESH',0,0),('HYBRID fast',1,1.),('HYBRID refined',3,.25)]:
        seed=0.; pred_v=None; evaluations=0; band=0
        if r:
            estimator=FieldEstimator(psi,h,eps,r)
            # Compare narrow-band estimate to the uncompressed sum and slope to finite differences.
            for c in [-OFFSET,-.12,0,.12,OFFSET]:
                v,d=estimator.evaluate(c); t=np.clip((c-estimator.q)/estimator.eps,-1,1)
                ref=estimator.weight*np.sum(.5+t*(.75-.25*t*t))
                assert abs(v-ref)<1e-5
                if abs(c)<OFFSET:
                    vp=estimator.evaluate(c+1e-6)[0]; vm=estimator.evaluate(c-1e-6)[0]
                    assert abs((vp-vm)/2e-6-d)/max(d,1)<1e-6
            assert estimator.predict(target*100) is None
            estimator.evals=0
            prediction=estimator.predict(target)
            if prediction is not None: seed,pred_v=prediction
            evaluations=estimator.evals; band=len(estimator.band)
        c,v,trace=mesh_solve(psi,h,target,seed)
        row=dict(mode=mode,subsamples=r,epsilon_voxels=eps,field_evaluations=evaluations,band_samples=band,
            predicted_iso_mm=seed,predicted_volume_mm3=pred_v,first_mesh_volume_mm3=trace[0][1],
            first_mesh_error_percent=100*(trace[0][1]-target)/target,mesh_extractions=len(trace),final_iso_mm=c,
            final_mesh_volume_mm3=v,final_mesh_error_percent=100*(v-target)/target)
        rows.append(row); print(row)
    with (ROOT/'benchmark_results.csv').open('w',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=rows[0].keys()); writer.writeheader(); writer.writerows(rows)
    print('All Python numerical checks passed.')

if __name__=='__main__': main()
