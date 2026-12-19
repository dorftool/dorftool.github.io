"""V8.1: legal candidates only, explicit price for losing perfect eligibility."""
from dataclasses import dataclass
import numpy as np


@dataclass(frozen=True)
class Guard:
    lost_perfect: float = .75
    min_refund: int = 2

    def __post_init__(self):
        if not np.isfinite(self.lost_perfect) or self.lost_perfect<0 or self.min_refund<2:
            raise ValueError('Invalid guard parameters')


def select(scores,wrong,spoiled,refund,guard):
    # Base V8 includes a fixed damage term. This is an additional learned-policy
    # correction, charged once per newly ineligible tile, not once per contact.
    damage = (wrong>0).astype(int)+spoiled
    adjusted = scores-guard.lost_perfect*damage
    fewest = wrong.min()
    allowed = wrong==fewest
    if fewest==0:
        # If an equally rewarding clean move exists, there is no reason to pay.
        allowed |= (refund>=guard.min_refund) & (refund>refund[allowed].max())
    return int(np.where(allowed,adjusted,-np.inf).argmax())


def decide(result,guard):
    b,scores,base = result
    a = b[2].T
    refund = a[2]+5*(a[3]+a[4])
    i = select(scores,a[1],a[8],refund,guard)
    return b,i,int(scores.argmax())
