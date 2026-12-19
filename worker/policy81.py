"""Trainable V8.1: keep every legal action, including every refund tradeoff."""
import numpy as np

SCHEMA='v81-soft-1'
NAMES=('perfect','own_future','neighbor_future','hole_risk','wrong_edges','task','flag',
       'progress','failure','near','compact','share','closure','preview','short_risk',
       'urgent_perfect','urgent_task','urgent_flag','urgent_closure',
       'lose_self','lose_neighbors','unpaid_wrong','urgent_wrong')
SCALE=np.array([.25,.28,.28,.32,.28,.56,.65,.32,.35,.14,.10,.14,.36,.20,.21,
                .62,.63,.63,.41,.31,.34,.50,.51])

def initial(v):
    # Split V8's capped cash between simultaneous quest/flag rewards.
    p,f,h,m,q,g,b,n,c,s,k,r,t,u=v
    return np.array([p,f,f,h,m,q,q,g,b,n,c,s,k,r,t,u,u,u,.5*u,0.,0.,0.,0.])

def weights(start,z):
    w=start+SCALE*np.clip(z,-3,3)
    w[19:22]=np.maximum(0,w[19:22])
    return w

class Policy:
    def __init__(self,w):
        self.w=np.asarray(w,dtype=np.float64)
        if self.w.shape!=(len(NAMES),) or not np.isfinite(self.w).all():
            raise ValueError('Invalid V8.1 policy')

    def __call__(self,x,values,own,tiles,base):
        a=values.T
        own=own.astype(np.float32)
        urgent=min(1.,max(0.,(20-tiles)/18.))
        pay=a[3]+a[4]
        bad=a[1]>0
        # Feature groups are independently adjustable; the old cash term is removed.
        split=2*urgent/np.maximum(pay,1.)
        parts=np.stack((x[0],own,x[1]-own,x[2],x[3],a[3],a[4],*x[5:13],
                        urgent*np.minimum(2,a[2])*(pay==0),split*a[3],split*a[4],
                        urgent*x[10],-bad.astype(float),-a[8],
                        -((pay==0)&(a[2]<2)&bad).astype(float),urgent*bad))
        return base+self.w@parts
