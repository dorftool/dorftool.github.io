"""V8: a low-dimensional policy trained directly on complete game outcomes."""
import numpy as np
from survival_v61 import encode, inputs

NAMES = ('perfect','potential','hole_risk','mismatch','task','progress','failure',
         'near','compact','share','flags','preview','short_risk','low_stack')
# Corrections relative to V6.1. Train all coefficients, not a hard order of moves.
START = np.array([.36,.40,.25,.6,.75,.48,.30,.15,.13,.14,.42,.36,.25,1.10])
SCALE = np.array([.34,.40,.60,.48,.85,.53,.45,.17,.14,.21,.53,.33,.32,.88])


def choose(game, fill, weights,*,return_scores=False):
    batch = encode(game)
    if batch is None:
        return None
    signals = []
    prior, x = inputs(game,batch,fill,signals=signals)
    preview,short = signals
    a = batch[2].T
    progress, shared, seal = game.strategic.T
    urgency = np.clip((20-game.state.tiles)/18.,0.,1.)
    payday = a[3]+a[4]
    # Place no value on tile rewards after the game ends. A single tile left
    # requires a refund to continue, but all legal moves remain scoreable.
    cash = urgency*(np.minimum(2,a[2]+5*payday)+.5*seal)
    features = np.stack((a[2],x[:,9],-x[:,8],-a[1],payday,progress,-a[6],
                         a[10],-a[11],shared,seal,preview,-short,cash))
    scores = (weights(features,batch[2],x[:,10],game.state.tiles,prior) if callable(weights)
              else prior + weights @ features)
    if not np.isfinite(scores).all():
        raise ValueError('Nonfinite V8 score')
    if return_scores:
        return batch,scores,prior
    return batch,int(scores.argmax()),int(prior.argmax())
