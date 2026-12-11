import numpy as np
from scipy.ndimage import gaussian_filter
from scipy.sparse import coo_matrix
import trimesh
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from mpl_toolkits.mplot3d.art3d import Poly3DCollection
from pathlib import Path
OUT=Path(__file__).parent / "hybrid_benchmark_output"
OUT.mkdir(exist_ok=True)
R=.3-1e-8; STEP=.1; TOL=.001
# Solid: stepped, asymmetric footprint, raised ridge, notch; unit cells in mm.
heights=np.array([[4,4,4,4,4,4],[4,4,5,5,4,4],[4,4,5,5,4,4],[5,5,6,6,5,4],[5,5,6,6,5,4],[5,5,5,5,4,3],[4,4,4,4,3,0],[4,4,4,3,0,0],[3,3,3,3,0,0]])
cells={(i,j,k) for i in range(heights.shape[0]) for j in range(heights.shape[1]) for k in range(heights[i,j])}
vs=[]; fs=[]; ids={}; boxes=[]
for c in sorted(cells):
 c=np.array(c)
 for d in range(3):
  for sign in [-1,1]:
   n=np.zeros(3,int); n[d]=sign
   if tuple(c+n) in cells: continue
   e=np.eye(3,dtype=int); a,b=e[(d+1)%3],e[(d+2)%3]; base=c+e[d]*(sign>0)
   corners=[base,base+a,base+a+b,base+b]
   boxes.append((np.min(corners,axis=0),np.max(corners,axis=0)))
   q=[]
   for x in corners:
    key=tuple(x)
    if key not in ids: ids[key]=len(vs); vs.append(x)
    q.append(ids[key])
   if sign<0: q=q[::-1]
   fs.extend([[q[0],q[1],q[2]],[q[0],q[2],q[3]]])
coarse=np.array(vs,float); cf=np.array(fs,int)
assert trimesh.Trimesh(coarse,cf,process=False).is_watertight

def refine(v,f,maxedge=.5):
 for _ in range(6):
  edges=np.unique(np.sort(np.concatenate([f[:,[0,1]],f[:,[1,2]],f[:,[2,0]]]),axis=1),axis=0)
  edges=edges[np.linalg.norm(v[edges[:,0]]-v[edges[:,1]],axis=1)>maxedge*(1+1e-12)]
  if not len(edges): break
  m={tuple(e):len(v)+i for i,e in enumerate(edges)}; v=np.vstack([v,v[edges].mean(axis=1)]); out=[]
  def quality(t):
   a,b,c=v[list(t)]; return 2*np.sqrt(3)*np.linalg.norm(np.cross(b-a,c-a))/(np.sum((a-b)**2)+np.sum((b-c)**2)+np.sum((c-a)**2))
  for a,b,c in f:
   x,y,z=[m.get(tuple(sorted(e)),-1) for e in [(a,b),(b,c),(c,a)]]; mask=(x>=0)+2*(y>=0)+4*(z>=0)
   if mask==0: out.append((a,b,c))
   elif mask==7: out.extend([(a,x,z),(x,b,y),(z,y,c),(x,y,z)])
   elif mask in [1,2,4]:
    a,b,c,x={1:(a,b,c,x),2:(b,c,a,y),4:(c,a,b,z)}[mask]; out.extend([(a,x,c),(x,b,c)])
   else:
    a,b,c,x,y={3:(a,b,c,x,y),6:(b,c,a,y,z),5:(c,a,b,z,x)}[mask]; out.append((x,b,y)); q1=[(a,x,y),(a,y,c)]; q2=[(a,x,c),(x,y,c)]; out.extend(q1 if min(map(quality,q1))>=min(map(quality,q2)) else q2)
  f=np.array(out,int)
 return v,f
v,f=refine(coarse,cf); origin=v[0]; n=len(v)
def clamp(x):
 d=x-v; return v+d*np.minimum(1,R/np.maximum(np.linalg.norm(d,axis=1),1e-30))[:,None]
def normals(x):
 a,b,c=x[f].transpose(1,0,2); return np.cross(b-a,c-a)
n0=normals(v); n02=np.sum(n0*n0,axis=1)
def safe(x):
 nn=normals(x); q=np.sum(nn*nn,axis=1); return np.all((q>1e-24)&(q>=.01*n02)&(np.sum(n0*nn,axis=1)>0))
def vol(x):
 a,b,c=(x-origin)[f].transpose(1,0,2); return np.sum(a*np.cross(b,c))/6
V=vol(v)
assert abs(V-len(cells))<1e-9 and abs(V-trimesh.Trimesh(coarse,cf,process=False).volume)<1e-9
assert trimesh.Trimesh(v,f,process=False).is_watertight

def correct(candidate):
 x=candidate.copy(); steps=0
 def accept(x): return abs(vol(x)-V)/V<=TOL and safe(x) and len(np.unique(x,axis=0))==n
 if safe(x):
  for _ in range(12):
   if accept(x): return x,1,steps
   a,b,c=(x-origin)[f].transpose(1,0,2); g=np.zeros_like(x); w=np.zeros(n); area=np.linalg.norm(np.cross(b-a,c-a),axis=1)/6
   for j,gg in enumerate([np.cross(b,c),np.cross(c,a),np.cross(a,b)]):
    np.add.at(g,f[:,j],gg/6); np.add.at(w,f[:,j],area)
   gl=np.linalg.norm(g,axis=1); u=g/gl[:,None]; rr=x-v; bb=np.sum(rr*u,axis=1); cc=np.sum(rr*rr,axis=1)-R*R; root=np.sqrt(np.maximum(0,bb*bb-cc)); lo=np.maximum(-STEP,np.minimum(0,-bb-root)); hi=np.minimum(STEP,np.maximum(0,-bb+root)); slope=gl/w
   needed=V-vol(x); target=np.clip(needed,gl@lo,gl@hi); left=min(0,np.min(lo/slope)); right=max(0,np.max(hi/slope))
   for k in range(36):
    mid=(left+right)/2
    if gl@np.clip(mid*slope,lo,hi)<target: left=mid
    else: right=mid
   du=np.clip((left+right)/2*slope,lo,hi)
   for k in range(12):
    trial=clamp(x+u*(du*2**(-k))[:,None]); err=abs(vol(trial)-V)
    if safe(trial) and err<abs(needed): x=trial;steps+=1;break
   else: break
  if accept(x): return x,1,steps
 for k in range(1,17):
  x=v+(candidate-v)*2**(-k)
  if accept(x): return x,2**(-k),steps
 raise RuntimeError('no acceptable result')

# Exact signed distances from grid nodes to the axis-aligned exposed boundary squares.
h=.5; low=coarse.min(0)-4; high=coarse.max(0)+4; axes=[np.arange(a,b+h/2,h) for a,b in zip(low,high)]; shape=tuple(map(len,axes)); pts=np.stack(np.meshgrid(*axes,indexing='ij'),-1).reshape(-1,3); dist=np.full(len(pts),np.inf)
for lo,hi in boxes:
 d=np.maximum(np.maximum(lo-pts,pts-hi),0);dist=np.minimum(dist,np.sum(d*d,axis=1))
inside=np.array([tuple(np.floor(x).astype(int)) in cells for x in pts]); raw=np.sqrt(dist)*np.where(inside,-1,1); grid=raw.reshape(shape)

def sdf(sigma):
 field=gaussian_filter(grid,sigma/h,mode='nearest',truncate=3.)
 def sample(x):
  q=(x-low)/h; ij=np.floor(q).astype(int); t=q-ij; val=np.zeros(len(x)); grad=np.zeros_like(x)
  for i in (0,1):
   for j in (0,1):
    for k in (0,1):
     bit=np.array([i,j,k]); w=np.where(bit,t,1-t); data=field[tuple((ij+bit).T)]; val+=data*np.prod(w,axis=1)
     for d in range(3): grad[:,d]+=data*(2*bit[d]-1)*w[:,(d+1)%3]*w[:,(d+2)%3]/h
  return val,grad
 x=v.copy()
 for _ in range(8):
  phi,g=sample(x); norm2=np.sum(g*g,axis=1); step=-phi[:,None]*g/np.maximum(norm2,1e-30)[:,None]; step*=np.minimum(1,STEP/np.maximum(np.linalg.norm(step,axis=1),1e-30))[:,None]; active=(np.abs(phi)>1e-6)&(norm2>1e-12)
  for j in range(10):
   trial=clamp(x+step*2**(-j)); nextphi,_=sample(trial); ok=active&(np.abs(nextphi)<np.abs(phi))&(np.linalg.norm(trial-x,axis=1)>1e-10); x[ok]=trial[ok]; active[ok]=False
 return x
edges=np.unique(np.sort(np.concatenate([f[:,[0,1]],f[:,[1,2]],f[:,[2,0]]]),axis=1),axis=0); a,b=edges.T; adj=coo_matrix((np.ones(len(a)*2),(np.r_[a,b],np.r_[b,a])),shape=(n,n)).tocsr(); deg=np.asarray(adj.sum(1))
def taubin(mu=-.31, initial=None, iterations=100):
 x=v.copy() if initial is None else clamp(initial.copy())
 for _ in range(iterations):
  x=x+.30*(adj@x/deg-x); x=x+mu*(adj@x/deg-x);x=clamp(x)
 return x
mesh=trimesh.Trimesh(v,f,process=False); pair=mesh.face_adjacency; ed=mesh.face_adjacency_edges; length=np.linalg.norm(v[ed[:,0]]-v[ed[:,1]],axis=1)
def angles(x):
 nn=normals(x);nn/=np.linalg.norm(nn,axis=1)[:,None];return np.degrees(np.arccos(np.clip(np.sum(nn[pair[:,0]]*nn[pair[:,1]],axis=1),-1,1)))
crease=angles(v)>60

def metrics(x):
 d=np.linalg.norm(x-v,axis=1); ang=angles(x);return [100*(vol(x)-V)/V,d.max(),np.sqrt(np.mean(d*d)),np.sum(d[len(coarse):]>1e-6),np.average(ang[crease],weights=length[crease]),100*np.sum(length[crease]*(ang[crease]>60))/sum(length[crease]),safe(x)]
# Numerical analogue, not execution of the native C# code.
import csv
seed=sdf(.5)
assert np.allclose(taubin(initial=v),taubin(),rtol=0,atol=1e-12)
assert np.allclose(taubin(initial=seed,iterations=0),seed,rtol=0,atol=1e-12)
assert np.max(np.linalg.norm(taubin(initial=v+np.array([.6,0,0]),iterations=0)-v,axis=1))<=.3
rows=[]; results={}
for name,candidate in [('SDFD',seed),('VCF',taubin()),('Hybrid 0.25',taubin(initial=v+.25*(seed-v))),('Hybrid 0.50',taubin(initial=v+.5*(seed-v))),('Hybrid 1.00',taubin(initial=seed)),('SDFD sigma 1',sdf(1.0)),('Hybrid 0.25 sigma 1',taubin(initial=v+.25*(sdf(1.0)-v)))]:
 x,blend,steps=correct(candidate); before=metrics(candidate); after=metrics(x)
 assert after[1]<=.3 and abs(after[0])<=.1 and after[6]
 assert trimesh.Trimesh(x,f,process=False).is_watertight
 rows.append([name,before[0],after[0],after[1],after[2],after[4],after[5],blend,steps]); results[name]=x
 print(name, 'final volume %, max mm, RMS mm, crease angle, >60deg %, blend, steps:',after[0],after[1],after[2],after[4],after[5],blend,steps)
with open(OUT/'hybrid_benchmark.csv','w',newline='') as out:
 writer=csv.writer(out); writer.writerow(['mode','candidate_volume_error_pct','final_volume_error_pct','max_displacement_mm','rms_displacement_mm','weighted_mean_crease_deg','crease_length_above_60_pct','retained_blend','volume_steps']); writer.writerows(rows)
fig=plt.figure(figsize=(13,9),layout='constrained')
for i,(name,x) in enumerate([('Refined reference',v),('SDFD',results['SDFD']),('VCF',results['VCF']),('Hybrid 0.25',results['Hybrid 0.25'])]):
 ax=fig.add_subplot(2,2,i+1,projection='3d'); tri=x[f]; nn=normals(x); nn/=np.linalg.norm(nn,axis=1)[:,None]; shade=.28+.68*np.clip(nn@np.array([-.35,-.45,.82]),0,1); coll=Poly3DCollection(tri,facecolors=plt.cm.Greys_r(shade),edgecolors='none'); ax.add_collection3d(coll); ax.set(xlim=(-.5,9.5),ylim=(-.5,6.5),zlim=(-.5,6.5),title=f'{name} | crease {metrics(x)[4]:.1f}°'); ax.set_box_aspect((10,7,7)); ax.view_init(29,-125); ax.set_axis_off()
fig.suptitle('Irregular stepped solid — final corrected geometry',fontsize=16);fig.savefig(OUT/'hybrid_comparison.png',dpi=160);plt.close(fig)
for name,x in [('reference',v),('sdfd',results['SDFD']),('vcf',results['VCF']),('hybrid',results['Hybrid 0.25'])]: trimesh.Trimesh(x,f,process=False).export(OUT/(name+'.stl'))
